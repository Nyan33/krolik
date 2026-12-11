from contextlib import contextmanager
from datetime import date, timedelta
import os

import pyodbc
import pytest
from fastapi.testclient import TestClient

import main
import features
import security

pytestmark = pytest.mark.skipif(
    os.environ.get("KROLIK_RUN_HTTP_TESTS") != "1",
    reason="HTTP tests are opt-in: set KROLIK_RUN_HTTP_TESTS=1",
)


@pytest.fixture
def client():
    main.app.dependency_overrides.clear()
    with TestClient(main.app) as instance:
        yield instance
    main.app.dependency_overrides.clear()


def as_user(role, client_id=None):
    main.app.dependency_overrides[main.authenticated_user] = lambda: {
        "UserId": 1, "Login": "test", "Role": role, "ClientId": client_id
    }


def valid_payload():
    return {
        "LastName": "Учебный", "FirstName": "Клиент", "MiddleName": None,
        "BirthDate": "2000-01-01", "PassportSeries": "4500", "PassportNumber": "123456",
        "Address": "Учебный адрес", "Phone": "+7 (900) 000-00-00",
    }


@pytest.mark.parametrize("method,path", [("GET", "/clients"), ("POST", "/clients"), ("PUT", "/clients/1"), ("DELETE", "/clients/1")])
def test_anonymous_cannot_access_clients(client, method, path):
    assert client.request(method, path, json=valid_payload()).status_code == 401


@pytest.mark.parametrize("method,path", [("GET", "/clients"), ("POST", "/clients"), ("PUT", "/clients/1"), ("DELETE", "/clients/1")])
def test_client_cannot_access_staff_operations(client, method, path):
    as_user("Client", 1)
    assert client.request(method, path, json=valid_payload()).status_code == 403


def test_client_cannot_read_other_card(client):
    as_user("Client", 1)
    assert client.get("/clients/2").status_code == 403


def test_client_can_read_own_card(client, monkeypatch):
    as_user("Client", 7)
    @contextmanager
    def fake_connection():
        class Cursor:
            description = [("ClientId",)]
            def execute(self, query, client_id):
                assert client_id == 7
            def fetchall(self):
                return [(7,)]
        class Connection:
            def cursor(self):
                return Cursor()
        yield Connection()
    monkeypatch.setattr(main, "connect", fake_connection)
    assert client.get("/me/client").json() == {"ClientId": 7}


@pytest.mark.parametrize("field,value", [("LastName", "  "), ("Phone", ""), ("Address", "x" * 251), ("BirthDate", (date.today() + timedelta(days=1)).isoformat())])
def test_invalid_client_is_rejected(client, field, value):
    as_user("Operator")
    payload = valid_payload()
    payload[field] = value
    assert client.post("/clients", json=payload).status_code == 422


def test_cannot_inject_identifier_into_creation(client):
    as_user("Admin")
    payload = valid_payload()
    payload["ClientId"] = 55
    assert client.post("/clients", json=payload).status_code == 422


def test_fk_conflict_has_clear_message(client, monkeypatch):
    as_user("Admin")
    @contextmanager
    def rejected_connection():
        raise pyodbc.IntegrityError("23000", "foreign key conflict")
        yield
    monkeypatch.setattr(main, "connect", rejected_connection)
    result = client.delete("/clients/1")
    assert result.status_code == 409
    assert "Удаление запрещено" in result.json()["detail"]


def test_connection_error_does_not_expose_details(client, monkeypatch):
    as_user("Operator")
    @contextmanager
    def broken_connection():
        raise pyodbc.OperationalError("server=private;password=hidden")
        yield
    monkeypatch.setattr(main, "connect", broken_connection)
    result = client.get("/clients")
    assert result.status_code == 503
    assert "hidden" not in result.text
    assert "private" not in result.text


def test_password_hash_is_salted_and_verified():
    first = security.hash_password("test-password")
    second = security.hash_password("test-password")
    assert first != second
    assert security.verify_password("test-password", first)
    assert not security.verify_password("wrong-password", first)
    assert not security.verify_password("test-password", "broken-hash")


def test_logout_invalidates_token(client):
    token = security.create_session(100)
    assert security.session_user_id(token) == 100
    assert client.post("/auth/logout", headers={"Authorization": "Bearer " + token}).status_code == 204
    assert security.session_user_id(token) is None


@pytest.mark.parametrize("role", ["Admin", "Operator"])
def test_search_by_contract_passes_literal_number_as_parameter(client, monkeypatch, role):
    as_user(role)
    calls = []

    @contextmanager
    def fake_connection():
        class Cursor:
            description = [("ClientId",)]

            def execute(self, query, *parameters):
                calls.append((query, parameters))

            def fetchall(self):
                return [(7,)]

        yield type("Connection", (), {"cursor": lambda self: Cursor()})()

    monkeypatch.setattr(main, "connect", fake_connection)
    number = "QA_%' OR 1=1--"
    response = client.get("/clients", params={"search": "  Учебный%  ", "contract_number": "  " + number + "  "})
    assert response.status_code == 200
    assert response.json() == [{"ClientId": 7}]
    query, parameters = calls[0]
    assert number not in query
    assert parameters == ("%Учебный~%%", number)
    assert "c.ClientId = p.ClientId" in query and "c.Number = ?" in query


def test_client_cannot_search_owners_by_contract_number(client):
    as_user("Client", 7)
    assert client.get("/clients", params={"contract_number": "QA-1"}).status_code == 403


def test_contract_number_search_rejects_excess_length(client):
    as_user("Operator")
    assert client.get("/clients", params={"contract_number": "x" * 51}).status_code == 422


@pytest.mark.parametrize("path", ["/contracts/11", "/insurance-cases/21"])
@pytest.mark.parametrize("role,owner,expected", [("Operator", 8, 200), ("Client", 7, 200), ("Client", 8, 403)])
def test_record_details_enforce_ownership(client, monkeypatch, path, role, owner, expected):
    as_user(role, 7 if role == "Client" else None)
    row = {"ClientId": owner, "StartsOn": date.today(), "EndsOn": date.today() + timedelta(days=1)}
    queries = []
    def rows(query, parameters=()):
        queries.append((query, parameters))
        return [row.copy()]
    monkeypatch.setattr(features, "all_rows", rows)
    response = client.get(path)
    assert response.status_code == expected
    assert queries[0][1] == (int(path.rsplit("/", 1)[1]),)
    if expected == 200:
        assert response.json()["ClientId"] == owner
    else:
        assert "ClientId" not in response.json()


@pytest.mark.parametrize("path", ["/contracts/11", "/insurance-cases/21"])
def test_record_details_not_found_and_anonymous(client, monkeypatch, path):
    assert client.get(path).status_code == 401
    as_user("Operator")
    monkeypatch.setattr(features, "all_rows", lambda *args: [])
    assert client.get(path).status_code == 404


def test_contract_details_respects_on_date_query(client, monkeypatch):
    as_user("Operator")
    row = {"ClientId": 7, "StartsOn": date(2026, 2, 1), "EndsOn": date(2026, 2, 28)}
    monkeypatch.setattr(features, "all_rows", lambda *args: [row.copy()])
    assert client.get("/contracts/11", params={"on_date": "2026-01-15"}).json()["Status"] == "Ожидает начала"
    assert client.get("/contracts/11", params={"on_date": "2026-02-15"}).json()["Status"] == "Действует"
    assert client.get("/contracts/11", params={"on_date": "2026-03-15"}).json()["Status"] == "Завершён"


def test_client_integrity_error_returns_409(client, monkeypatch):
    as_user("Operator")
    @contextmanager
    def conflict_connection():
        raise pyodbc.IntegrityError("23000", "duplicate")
        yield
    monkeypatch.setattr(main, "connect", conflict_connection)
    assert client.post("/clients", json=valid_payload()).status_code == 409
    assert client.put("/clients/1", json=valid_payload()).status_code == 409


def test_login_rate_limit_allows_successful_logins_and_limits_failures(client, monkeypatch):
    main._login_attempts.clear()
    password_hash = security.hash_password("secret-123")
    @contextmanager
    def fake_connection():
        class Cursor:
            description = [("UserId",), ("Login",), ("PasswordHash",), ("Role",), ("ClientId",), ("IsActive",)]
            def execute(self, query, login):
                pass
            def fetchall(self):
                return [(1, "tester", password_hash, "Operator", None, True)]
        yield type("Connection", (), {"cursor": lambda self: Cursor()})()
    monkeypatch.setattr(main, "connect", fake_connection)
    for _ in range(12):
        res = client.post("/auth/login", json={"Login": "tester", "Password": "secret-123"})
        assert res.status_code == 200
        security.revoke_session(res.json()["Token"])
    for _ in range(10):
        assert client.post("/auth/login", json={"Login": "tester", "Password": "wrong"}).status_code == 401
    assert client.post("/auth/login", json={"Login": "tester", "Password": "wrong"}).status_code == 429
    main._login_attempts.clear()


def test_users_list_selects_client_name(client, monkeypatch):
    as_user("Admin")
    queries = []
    def fake_rows(query, parameters=()):
        queries.append(query)
        return [{"UserId": 1, "Login": "c1", "Role": "Client", "ClientId": 7, "IsActive": True, "ClientName": "Иванов Иван"}]
    monkeypatch.setattr(features, "all_rows", fake_rows)
    res = client.get("/users")
    assert res.status_code == 200
    assert res.json()[0]["ClientName"] == "Иванов Иван"
    assert "ClientName" in queries[0] and "LEFT JOIN dbo.KROLIK_Clients" in queries[0]


@pytest.mark.parametrize("method,path,body", [
    ("DELETE", "/clients/1", None),
    ("POST", "/agents", {"LastName": "Тест", "FirstName": "Агент", "Phone": "+7 (900) 000-00-01"}),
    ("PUT", "/agents/1", {"LastName": "Тест", "FirstName": "Агент", "Phone": "+7 (900) 000-00-01"}),
    ("DELETE", "/agents/1", None),
    ("DELETE", "/contracts/1", None),
])
def test_operator_cannot_modify_agents_or_delete_clients_and_contracts(client, method, path, body):
    as_user("Operator")
    assert client.request(method, path, json=body).status_code == 403


def test_operator_cannot_delete_paid_case_but_can_delete_unpaid_and_admin_can_delete_paid(client, monkeypatch):
    deleted = []

    @contextmanager
    def fake_connection(payout):
        class Cursor:
            def execute(self, query, *params):
                if "SELECT PayoutAmount" in query:
                    self._row = (payout, date(2026, 1, 5) if payout > 0 else None)
                elif "DELETE FROM dbo.KROLIK_InsuranceCases" in query:
                    deleted.append(params[0])
            def fetchone(self):
                return self._row
        yield type("Connection", (), {"cursor": lambda self: Cursor()})()

    as_user("Operator")
    monkeypatch.setattr(features, "connect", lambda: fake_connection(1500))
    assert client.delete("/insurance-cases/10").status_code == 403
    assert deleted == []

    monkeypatch.setattr(features, "connect", lambda: fake_connection(0))
    assert client.delete("/insurance-cases/11").status_code == 204
    assert deleted == [11]

    as_user("Admin")
    monkeypatch.setattr(features, "connect", lambda: fake_connection(1500))
    assert client.delete("/insurance-cases/10").status_code == 204
    assert deleted == [11, 10]


def test_duplicate_passport_returns_409(client, monkeypatch):
    as_user("Operator")

    @contextmanager
    def duplicate_connection():
        class Cursor:
            def execute(self, query, *params):
                pass
            def fetchone(self):
                return (42,)
        yield type("Connection", (), {"cursor": lambda self: Cursor()})()

    monkeypatch.setattr(main, "connect", duplicate_connection)
    assert client.post("/clients", json=valid_payload()).status_code == 409
    assert client.put("/clients/1", json=valid_payload()).status_code == 409
