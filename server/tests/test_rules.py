from contextlib import contextmanager
from datetime import date, timedelta
from types import SimpleNamespace

import pytest
from fastapi import HTTPException
from fastapi.security import HTTPAuthorizationCredentials
from pydantic import ValidationError

import main
import security
from models import ClientInput, LoginRequest


def payload():
    return {
        "LastName": "Учебный", "FirstName": "Клиент", "MiddleName": "",
        "BirthDate": "2000-01-01", "PassportSeries": "4500", "PassportNumber": "123456",
        "Address": "Учебный адрес", "Phone": "+7 (900) 000-00-00",
    }


def test_text_is_trimmed_and_empty_middle_name_is_null():
    value = payload()
    value["LastName"] = "  Учебный  "
    model = ClientInput.model_validate(value)
    assert model.last_name == "Учебный"
    assert model.middle_name is None
    assert model.model_dump(by_alias=True)["BirthDate"] == date(2000, 1, 1)


@pytest.mark.parametrize("field,value", [
    ("LastName", "  "), ("FirstName", ""), ("Phone", ""), ("Address", "x" * 251),
    ("PassportSeries", "x" * 11), ("BirthDate", "2026-02-30"),
    ("BirthDate", (date.today() + timedelta(days=1)).isoformat()),
])
def test_invalid_fields_are_rejected(field, value):
    data = payload()
    data[field] = value
    with pytest.raises(ValidationError):
        ClientInput.model_validate(data)


def test_client_id_cannot_be_submitted_as_input():
    with pytest.raises(ValidationError):
        ClientInput.model_validate({**payload(), "ClientId": 999})


def test_password_spaces_are_preserved():
    value = LoginRequest.model_validate({"Login": " admin ", "Password": " password "})
    assert value.login == "admin"
    assert value.password == " password "


@pytest.mark.parametrize("role", ["Admin", "Operator"])
def test_staff_roles_are_allowed(role):
    user = {"Role": role}
    assert main.staff_user(user) == user


def test_client_cannot_be_staff():
    with pytest.raises(HTTPException) as error:
        main.staff_user({"Role": "Client"})
    assert error.value.status_code == 403


def test_client_scope_rejects_other_person():
    main.restrict_client({"Role": "Client", "ClientId": 7}, 7)
    with pytest.raises(HTTPException) as error:
        main.restrict_client({"Role": "Client", "ClientId": 7}, 8)
    assert error.value.status_code == 403


def test_anonymous_and_invalid_sessions_are_rejected():
    for credentials in [None, HTTPAuthorizationCredentials(scheme="Bearer", credentials="invalid")]:
        with pytest.raises(HTTPException) as error:
            main.authenticated_user(credentials)
        assert error.value.status_code == 401


def test_disabled_user_loses_access_on_next_request(monkeypatch):
    token = security.create_session(100)
    @contextmanager
    def fake_connection():
        class Cursor:
            description = [("UserId",)]
            def execute(self, query, user_id):
                assert "IsActive = 1" in query
                assert user_id == 100
            def fetchall(self):
                return []
        yield SimpleNamespace(cursor=lambda: Cursor())
    monkeypatch.setattr(main, "connect", fake_connection)
    try:
        with pytest.raises(HTTPException) as error:
            main.authenticated_user(HTTPAuthorizationCredentials(scheme="Bearer", credentials=token))
        assert error.value.status_code == 401
    finally:
        security.revoke_session(token)


def test_passwords_use_unique_salts_and_verify():
    first = security.hash_password("test-password")
    second = security.hash_password("test-password")
    assert first != second
    assert security.verify_password("test-password", first)
    assert not security.verify_password("other-password", first)
    assert not security.verify_password("test-password", "broken")


def test_logout_revokes_session():
    token = security.create_session(101)
    assert security.session_user_id(token) == 101
    main.logout(HTTPAuthorizationCredentials(scheme="Bearer", credentials=token))
    assert security.session_user_id(token) is None


def test_revoke_user_sessions_clears_only_target_user():
    t1 = security.create_session(201)
    t2 = security.create_session(201)
    t3 = security.create_session(202)
    security.revoke_user_sessions(201)
    assert security.session_user_id(t1) is None
    assert security.session_user_id(t2) is None
    assert security.session_user_id(t3) == 202
    security.revoke_session(t3)


def test_expired_session_is_rejected(monkeypatch):
    token = security.create_session(102)
    future = security.time.time() + security.SESSION_SECONDS + 1
    monkeypatch.setattr(security.time, "time", lambda: future)
    assert security.session_user_id(token) is None


def test_api_documents_all_client_operations():
    paths = main.app.openapi()["paths"]
    assert {"get", "post"} <= set(paths["/clients"])
    assert {"get", "put", "delete"} <= set(paths["/clients/{client_id}"])
    assert paths["/clients"]["post"]["security"] == [{"HTTPBearer": []}]


def test_passport_and_phone_are_normalized():
    data = payload()
    data["PassportSeries"] = "45 12"
    data["PassportNumber"] = "123 456"
    data["Phone"] = "8 (999) 123-45-67"
    model = ClientInput.model_validate(data)
    assert model.passport_series == "4512"
    assert model.passport_number == "123456"
    assert model.phone == "+7 (999) 123-45-67"


@pytest.mark.parametrize("phone", ["9991234567", "79991234567", "+79991234567", "8-999-123-45-67"])
def test_russian_phone_formats_accepted(phone):
    data = payload()
    data["Phone"] = phone
    assert ClientInput.model_validate(data).phone == "+7 (999) 123-45-67"


@pytest.mark.parametrize("field,value", [
    ("PassportSeries", "123"), ("PassportSeries", "45ab"),
    ("PassportNumber", "12345"), ("PassportNumber", "12345a"),
    ("Phone", "+89991234567"), ("Phone", "12345"), ("Phone", "+1 (999) 123-45-67"), ("Phone", "79991234567+"),
])
def test_invalid_passport_or_phone_rejected(field, value):
    data = payload()
    data[field] = value
    with pytest.raises(ValidationError):
        ClientInput.model_validate(data)
