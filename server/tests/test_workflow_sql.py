"""Opt-in end-to-end checks on SQL Server; every inserted row is rolled back."""
from contextlib import contextmanager
from datetime import date, timedelta
from decimal import Decimal
import os
from types import SimpleNamespace
from uuid import uuid4

import pytest
from fastapi.testclient import TestClient

import db
import features
import main
import security

pytestmark = pytest.mark.skipif(
    os.environ.get("KROLIK_RUN_SQL_TESTS") != "1",
    reason="SQL tests require KROLIK_RUN_SQL_TESTS=1 and a configured SQL Server",
)


@pytest.fixture
def workflow(monkeypatch):
    prefix = "qa_" + uuid4().hex[:12]
    tokens = []
    overrides = dict(main.app.dependency_overrides)
    main.app.dependency_overrides.clear()
    with db.connect() as connection:
        connection.cursor().execute("SET XACT_ABORT OFF")

        @contextmanager
        def transaction():
            # Route handlers see real SQL and constraints but cannot commit test rows.
            yield connection

        monkeypatch.setattr(main, "connect", transaction)
        monkeypatch.setattr(features, "connect", transaction)
        password = uuid4().hex
        cursor = connection.cursor()
        cursor.execute("INSERT INTO dbo.KROLIK_Users (Login,PasswordHash,Role,IsActive) OUTPUT INSERTED.UserId VALUES (?,?,N'Admin',1)",
                       prefix, security.hash_password(password))
        admin_id = cursor.fetchone()[0]
        try:
            with TestClient(main.app) as api:
                response = api.post("/auth/login", json={"Login": prefix, "Password": password})
                assert response.status_code == 200
                token = response.json()["Token"]
                tokens.append(token)
                yield SimpleNamespace(api=api, admin={"Authorization": "Bearer " + token},
                                      prefix=prefix, password=password, tokens=tokens, admin_id=admin_id)
        finally:
            for token in tokens:
                security.revoke_session(token)
            connection.rollback()
            # Check rollback in the database, without exposing existing user data.
            remaining = connection.cursor().execute("SELECT COUNT(*) FROM dbo.KROLIK_Users WHERE Login=?", prefix).fetchone()[0]
            assert remaining == 0
            main.app.dependency_overrides.clear()
            main.app.dependency_overrides.update(overrides)


def saved(workflow, method, path, payload, headers=None, status=201):
    response = workflow.api.request(method, path, json=payload, headers=headers or workflow.admin)
    assert response.status_code == status, response.text
    return response.json() if response.content else None


def client_payload(name="Проверка", series="4500", number="123456"):
    return dict(LastName=name, FirstName="Учебный", MiddleName=None, BirthDate="2000-01-01",
                PassportSeries=series, PassportNumber=number, Address="Учебный адрес", Phone="+7 (900) 000-00-00")


def contract_payload(workflow, client_id, agent_id, type_id, suffix="active", offset=0):
    today = date.today()
    return dict(Number=workflow.prefix + "_" + suffix, ClientId=client_id, AgentId=agent_id,
                InsuranceTypeId=type_id, SignedOn=(today-timedelta(days=60)).isoformat(),
                StartsOn=(today+timedelta(days=offset-30)).isoformat(),
                EndsOn=(today+timedelta(days=offset+30)).isoformat(), CoverageAmount="100000.00")


def setup_records(workflow):
    client_id = saved(workflow, "POST", "/clients", client_payload(series="4501", number="100001"))["ClientId"]
    other_id = saved(workflow, "POST", "/clients", client_payload("Другой", series="4502", number="100002"))["ClientId"]
    agent_id = saved(workflow, "POST", "/agents", dict(LastName="Проверка", FirstName="Агент", Phone="+7 (900) 000-00-01"))["AgentId"]
    type_id = saved(workflow, "POST", "/insurance-types", {"Name": workflow.prefix})["InsuranceTypeId"]
    contract = contract_payload(workflow, client_id, agent_id, type_id)
    contract_id = saved(workflow, "POST", "/contracts", contract)["ContractId"]
    return client_id, other_id, agent_id, type_id, contract_id, contract


def test_client_contract_case_payout_report_and_errors(workflow):
    api, admin = workflow.api, workflow.admin
    client_id, other_id, agent_id, type_id, contract_id, contract = setup_records(workflow)
    detail = api.get(f"/contracts/{contract_id}", headers=admin)
    assert detail.status_code == 200 and detail.json()["Number"] == contract["Number"]
    updated = client_payload("Изменённый", series="4501", number="100001")
    saved(workflow, "PUT", f"/clients/{client_id}", updated, status=200)
    assert api.get(f"/clients/{client_id}", headers=admin).json()["LastName"] == "Изменённый"
    contract["CoverageAmount"] = "120000.00"
    saved(workflow, "PUT", f"/contracts/{contract_id}", contract, status=200)
    assert Decimal(str(api.get("/contracts", params={"client_id": client_id}, headers=admin).json()[0]["CoverageAmount"])) == 120000
    saved(workflow, "POST", "/contracts", contract, status=409)
    case = dict(ContractId=contract_id, OccurredOn=(date.today()-timedelta(days=2)).isoformat(),
                Description="Учебное событие", PayoutAmount="0", PaidOn=None)
    case_id = saved(workflow, "POST", "/insurance-cases", case)["InsuranceCaseId"]
    assert api.get(f"/insurance-cases/{case_id}", headers=admin).json()["ContractId"] == contract_id
    assert api.get("/insurance-cases", params={"client_id": client_id, "has_payout": False}, headers=admin).json()[0]["InsuranceCaseId"] == case_id
    assert api.get("/insurance-cases", params={"client_id": client_id, "has_payout": True}, headers=admin).json() == []
    saved(workflow, "PUT", f"/insurance-cases/{case_id}", {**case, "PayoutAmount": "2500.50"}, status=422)
    saved(workflow, "POST", "/insurance-cases", {**case, "OccurredOn": (date.today()-timedelta(days=31)).isoformat()}, status=422)
    saved(workflow, "PUT", f"/contracts/{contract_id}", {**contract, "StartsOn": date.today().isoformat()}, status=422)
    case.update(Description="Уточнённое событие", PayoutAmount="2500.50", PaidOn=date.today().isoformat())
    saved(workflow, "PUT", f"/insurance-cases/{case_id}", case, status=200)
    rows = api.get("/insurance-cases", params={"client_id": client_id, "has_payout": True}, headers=admin).json()
    assert len(rows) == 1 and rows[0]["Description"] == "Уточнённое событие"
    report = api.get("/reports/payouts", params={"start": date.today().isoformat(), "end": date.today().isoformat()}, headers=admin).json()
    assert case_id in {row["InsuranceCaseId"] for row in report["Rows"]}
    assert Decimal(str(report["Total"])) == sum(Decimal(str(row["PayoutAmount"])) for row in report["Rows"])
    assert api.get("/reports/payouts", params={"start": "2026-02-01", "end": "2026-01-01"}, headers=admin).status_code == 422
    for path in (f"/clients/{client_id}", f"/contracts/{contract_id}", f"/agents/{agent_id}", f"/insurance-types/{type_id}"):
        assert api.delete(path, headers=admin).status_code == 409
    assert api.delete(f"/insurance-cases/{case_id}", headers=admin).status_code == 204
    assert api.delete(f"/insurance-cases/{case_id}", headers=admin).status_code == 404
    assert api.delete(f"/contracts/{contract_id}", headers=admin).status_code == 204
    assert api.delete(f"/clients/{client_id}", headers=admin).status_code == 204


def test_contract_filters_and_date_boundaries(workflow):
    api, admin = workflow.api, workflow.admin
    client_id, _, agent_id, type_id, contract_id, contract = setup_records(workflow)
    second_agent = saved(workflow, "POST", "/agents", dict(LastName="Другой", FirstName="Агент", Phone="+7 (900) 000-00-02"))["AgentId"]
    second_type = saved(workflow, "POST", "/insurance-types", {"Name": workflow.prefix + "_second"})["InsuranceTypeId"]
    expired = contract_payload(workflow, client_id, second_agent, second_type, "expired", -31)
    expired["SignedOn"] = expired["StartsOn"]
    expired_id = saved(workflow, "POST", "/contracts", expired)["ContractId"]
    upcoming = contract_payload(workflow, client_id, second_agent, second_type, "upcoming", 31)
    upcoming_id = saved(workflow, "POST", "/contracts", upcoming)["ContractId"]

    def ids(**filters):
        result = api.get("/contracts", params={"client_id": client_id, **filters}, headers=admin)
        assert result.status_code == 200, result.text
        return {row["ContractId"] for row in result.json()}

    assert ids() == {contract_id, expired_id, upcoming_id}
    assert ids(agent_id=agent_id) == {contract_id}
    assert ids(insurance_type_id=type_id) == {contract_id}
    assert ids(agent_id=agent_id, insurance_type_id=second_type) == set()
    assert ids(status="active") == {contract_id}
    assert ids(status="expired") == {expired_id}
    assert ids(status="upcoming") == {upcoming_id}
    assert contract_id in ids(status="active", on_date=contract["StartsOn"])
    assert contract_id in ids(status="active", on_date=contract["EndsOn"])
    assert contract_id not in ids(status="active", on_date=(date.fromisoformat(contract["EndsOn"])+timedelta(days=1)).isoformat())
    assert ids(number=contract["Number"]) == {contract_id}
    def client_ids(**filters):
        result = api.get("/clients", params=filters, headers=admin)
        assert result.status_code == 200, result.text
        return [row["ClientId"] for row in result.json()]

    assert client_ids(contract_number="  " + contract["Number"] + "  ") == [client_id]
    assert client_ids(contract_number=expired["Number"]) == [client_id]
    assert client_ids(contract_number=contract["Number"], search="Проверка") == [client_id]
    assert client_ids(contract_number=contract["Number"], search="Другой") == []
    assert client_ids(contract_number=contract["Number"][:-1]) == []
    assert client_ids(contract_number=workflow.prefix + "_missing") == []
    assert client_ids(contract_number="' OR 1=1--") == []
    for filters in ({"status": "invalid"}, {"agent_id": 0}, {"insurance_type_id": -1}, {"on_date": "bad-date"}):
        assert api.get("/contracts", params=filters, headers=admin).status_code == 422


def test_roles_ownership_sessions_and_staff_edits(workflow):
    api, admin = workflow.api, workflow.admin
    client_id, other_id, agent_id, type_id, contract_id, contract = setup_records(workflow)
    other_contract = contract_payload(workflow, other_id, agent_id, type_id, "other")
    other_contract_id = saved(workflow, "POST", "/contracts", other_contract)["ContractId"]
    case_payload = dict(ContractId=contract_id, OccurredOn=date.today().isoformat(), Description="Проверка доступа", PayoutAmount="0", PaidOn=None)
    own_case = saved(workflow, "POST", "/insurance-cases", case_payload)["InsuranceCaseId"]
    other_case = saved(workflow, "POST", "/insurance-cases", {**case_payload, "ContractId": other_contract_id})["InsuranceCaseId"]
    headers = {}
    users = {}
    for role, linked_id in (("Operator", None), ("Client", client_id)):
        user = dict(Login=workflow.prefix + "_" + role, Password=workflow.password, Role=role, ClientId=linked_id, IsActive=True)
        users[role] = saved(workflow, "POST", "/users", user)["UserId"]
        response = api.post("/auth/login", json={"Login": user["Login"], "Password": workflow.password})
        assert response.status_code == 200
        token = response.json()["Token"]
        workflow.tokens.append(token)
        headers[role] = {"Authorization": "Bearer " + token}
    operator, customer = headers["Operator"], headers["Client"]
    assert api.get(f"/contracts/{contract_id}", headers=customer).status_code == 200
    assert api.get(f"/contracts/{other_contract_id}", headers=customer).status_code == 403
    assert api.get(f"/insurance-cases/{own_case}", headers=customer).status_code == 200
    assert api.get(f"/insurance-cases/{other_case}", headers=customer).status_code == 403
    assert api.get("/clients", params={"contract_number": contract["Number"]}, headers=operator).json()[0]["ClientId"] == client_id
    assert api.get("/clients", params={"contract_number": contract["Number"]}, headers=customer).status_code == 403
    assert api.get("/users", headers=admin).status_code == 200
    assert api.get("/users", headers=operator).status_code == 403
    assert api.post("/insurance-types", json={"Name": workflow.prefix + "_forbidden"}, headers=operator).status_code == 403
    assert api.put(f"/insurance-types/{type_id}", json={"Name": "Чужая операция"}, headers=operator).status_code == 403
    assert api.delete(f"/insurance-types/{type_id}", headers=operator).status_code == 403
    saved(workflow, "PUT", f"/contracts/{contract_id}", {**contract, "CoverageAmount": "150000"}, headers=operator, status=200)
    assert api.get("/me/client", headers=customer).json()["ClientId"] == client_id
    assert api.get(f"/clients/{other_id}", headers=customer).status_code == 403
    assert {row["ContractId"] for row in api.get("/contracts", headers=customer).json()} == {contract_id}
    assert {row["InsuranceCaseId"] for row in api.get("/insurance-cases", headers=customer).json()} == {own_case}
    assert api.get("/insurance-cases", params={"contract_id": other_contract_id}, headers=customer).json() == []
    for path in ("/contracts", "/insurance-cases"):
        assert api.get(path, params={"client_id": other_id}, headers=customer).status_code == 403
    for path in ("/clients", "/agents", "/insurance-types", "/users", "/reports/payouts?start=2026-01-01&end=2026-12-31"):
        assert api.get(path, headers=customer).status_code == 403
    for method, path, payload in (("POST", "/contracts", contract), ("PUT", f"/contracts/{contract_id}", contract),
                                  ("POST", "/insurance-cases", case_payload), ("PUT", f"/insurance-cases/{own_case}", case_payload),
                                  ("PUT", f"/clients/{client_id}", client_payload()), ("DELETE", f"/insurance-cases/{other_case}", None)):
        assert api.request(method, path, json=payload, headers=customer).status_code == 403
    saved(workflow, "PUT", f"/users/{users['Operator']}", dict(Login=workflow.prefix+"_Operator", Role="Operator", IsActive=False), status=200)
    assert api.get("/contracts", headers=operator).status_code == 401
    assert api.post("/auth/logout", headers=customer).status_code == 204
    assert api.get("/contracts", headers=customer).status_code == 401
