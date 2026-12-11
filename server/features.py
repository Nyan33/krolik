from datetime import date
from decimal import Decimal
from typing import Literal

import pyodbc
from fastapi import Depends, HTTPException, Query, Response
from pydantic import Field, field_validator, model_validator

from db import connect, rows_as_dicts
from models import ApiModel, normalize_russian_phone
from security import hash_password, revoke_user_sessions


class AgentInput(ApiModel):
    last_name: str = Field(min_length=1, max_length=50)
    first_name: str = Field(min_length=1, max_length=50)
    middle_name: str | None = Field(default=None, max_length=50)
    phone: str = Field(min_length=1, max_length=25)

    @field_validator("last_name", "first_name", "phone", mode="before")
    @classmethod
    def trim_required(cls, value):
        return value.strip() if isinstance(value, str) else value

    @field_validator("middle_name", mode="before")
    @classmethod
    def optional_middle_name(cls, value):
        if isinstance(value, str):
            value = value.strip()
            return value or None
        return value

    @field_validator("phone")
    @classmethod
    def check_phone(cls, value):
        return normalize_russian_phone(value)


class TypeInput(ApiModel):
    name: str = Field(min_length=1, max_length=100)

    @field_validator("name", mode="before")
    @classmethod
    def trim_name(cls, value):
        return value.strip() if isinstance(value, str) else value


class ContractInput(ApiModel):
    number: str = Field(min_length=1, max_length=50)
    client_id: int = Field(gt=0)
    agent_id: int = Field(gt=0)
    insurance_type_id: int = Field(gt=0)
    signed_on: date
    starts_on: date
    ends_on: date
    coverage_amount: Decimal = Field(gt=0, max_digits=18, decimal_places=2)

    @field_validator("number", mode="before")
    @classmethod
    def trim_number(cls, value):
        return value.strip() if isinstance(value, str) else value

    @model_validator(mode="after")
    def ordered_dates(self):
        if self.starts_on < self.signed_on or self.ends_on < self.starts_on:
            raise ValueError("Проверьте порядок дат договора: заключение, начало, окончание.")
        return self


class CaseInput(ApiModel):
    contract_id: int = Field(gt=0)
    occurred_on: date
    description: str = Field(min_length=1, max_length=1000)
    payout_amount: Decimal = Field(default=Decimal("0"), ge=0, max_digits=18, decimal_places=2)
    paid_on: date | None = None

    @field_validator("description", mode="before")
    @classmethod
    def trim_description(cls, value):
        return value.strip() if isinstance(value, str) else value

    @model_validator(mode="after")
    def payout_dates(self):
        if self.occurred_on > date.today():
            raise ValueError("Дата события не может быть в будущем.")
        if (self.payout_amount > 0) != (self.paid_on is not None):
            raise ValueError("Для выплаты одновременно укажите положительную сумму и дату.")
        if self.paid_on is not None and not self.occurred_on <= self.paid_on <= date.today():
            raise ValueError("Дата выплаты должна быть между датой события и сегодняшним днём.")
        return self


class UserInput(ApiModel):
    login: str = Field(min_length=1, max_length=64)
    password: str | None = Field(default=None, min_length=8, max_length=1024)
    role: str
    client_id: int | None = Field(default=None, gt=0)
    is_active: bool = True

    @field_validator("login", mode="before")
    @classmethod
    def trim_login(cls, value):
        return value.strip() if isinstance(value, str) else value

    @model_validator(mode="after")
    def role_link(self):
        if self.role not in ("Admin", "Operator", "Client"):
            raise ValueError("Выберите допустимую роль.")
        if (self.role == "Client") != (self.client_id is not None):
            raise ValueError("Карточка клиента указывается только для роли Client и обязательна для неё.")
        return self


def all_rows(sql, parameters=()):
    with connect() as connection:
        cursor = connection.cursor()
        cursor.execute(sql, *parameters)
        return rows_as_dicts(cursor)


def write_record(table, key, values, record_id=None, check=None, pre_lock=None):
    # Identifiers come exclusively from the constants in the route handlers below.
    try:
        with connect() as connection:
            cursor = connection.cursor()
            if pre_lock:
                pre_lock(cursor)
            if record_id is not None:
                cursor.execute(f"SELECT {key} FROM dbo.{table} WITH (UPDLOCK, HOLDLOCK) WHERE {key} = ?", record_id)
                if cursor.fetchone() is None:
                    raise HTTPException(404, "Запись не найдена.")
            if check:
                check(cursor)
            columns = list(values)
            if record_id is None:
                sql = f"INSERT INTO dbo.{table} ({', '.join(columns)}) OUTPUT INSERTED.{key} VALUES ({', '.join('?' for _ in columns)})"
                cursor.execute(sql, *values.values())
                record_id = cursor.fetchone()[0]
            else:
                sql = f"UPDATE dbo.{table} SET {', '.join(column + ' = ?' for column in columns)} WHERE {key} = ?"
                cursor.execute(sql, *values.values(), record_id)
        return {key: record_id}
    except pyodbc.IntegrityError:
        raise HTTPException(409, "Проверьте уникальность значения и выбранные связанные записи.") from None


def full_name_sql(alias):
    return f"RTRIM(CONCAT({alias}.LastName,N' ',{alias}.FirstName,CASE WHEN NULLIF({alias}.MiddleName,N'') IS NULL THEN N'' ELSE N' '+{alias}.MiddleName END))"


CONTRACT_SELECT = f"""SELECT c.*, {full_name_sql('p')} AS ClientName,
    {full_name_sql('a')} AS AgentName, t.Name AS TypeName
    FROM dbo.KROLIK_Contracts c JOIN dbo.KROLIK_Clients p ON p.ClientId=c.ClientId
    JOIN dbo.KROLIK_Agents a ON a.AgentId=c.AgentId
    JOIN dbo.KROLIK_InsuranceTypes t ON t.InsuranceTypeId=c.InsuranceTypeId"""
CASE_SELECT = f"""SELECT i.*, c.Number AS ContractNumber, c.ClientId,
    {full_name_sql('p')} AS ClientName
    FROM dbo.KROLIK_InsuranceCases i JOIN dbo.KROLIK_Contracts c ON c.ContractId=i.ContractId
    JOIN dbo.KROLIK_Clients p ON p.ClientId=c.ClientId"""


def register_features(app, authenticated_user, staff_user, admin_user=None):
    if admin_user is None:
        def admin_user(user=Depends(authenticated_user)):
            if user["Role"] != "Admin":
                raise HTTPException(403, "Операция доступна только администратору.")
            return user

    @app.get("/agents", tags=["Агенты"])
    def agents(user=Depends(staff_user)):
        return all_rows(f"""SELECT a.*, {full_name_sql('a')} AS FullName,
            (SELECT COUNT(*) FROM dbo.KROLIK_Contracts c WHERE c.AgentId=a.AgentId) AS ContractsCount
            FROM dbo.KROLIK_Agents a ORDER BY a.LastName,a.FirstName""")

    @app.post("/agents", status_code=201, tags=["Агенты"])
    def add_agent(payload: AgentInput, user=Depends(admin_user)):
        return write_record("KROLIK_Agents", "AgentId", payload.model_dump(by_alias=True))

    @app.put("/agents/{record_id}", tags=["Агенты"])
    def edit_agent(record_id: int, payload: AgentInput, user=Depends(admin_user)):
        return write_record("KROLIK_Agents", "AgentId", payload.model_dump(by_alias=True), record_id)

    @app.get("/insurance-types", tags=["Виды страхования"])
    def insurance_types(user=Depends(staff_user)):
        return all_rows("SELECT InsuranceTypeId, Name FROM dbo.KROLIK_InsuranceTypes ORDER BY Name")

    @app.post("/insurance-types", status_code=201, tags=["Виды страхования"])
    def add_type(payload: TypeInput, user=Depends(admin_user)):
        return write_record("KROLIK_InsuranceTypes", "InsuranceTypeId", payload.model_dump(by_alias=True))

    @app.put("/insurance-types/{record_id}", tags=["Виды страхования"])
    def edit_type(record_id: int, payload: TypeInput, user=Depends(admin_user)):
        return write_record("KROLIK_InsuranceTypes", "InsuranceTypeId", payload.model_dump(by_alias=True), record_id)

    @app.get("/contracts", tags=["Договоры"])
    def contracts(
        client_id: int | None = Query(default=None, gt=0),
        number: str = Query(default="", max_length=50),
        agent_id: int | None = Query(default=None, gt=0),
        insurance_type_id: int | None = Query(default=None, gt=0),
        status: Literal["active", "expired", "upcoming"] | None = None,
        on_date: date | None = None,
        user=Depends(authenticated_user),
    ):
        clauses, params = [], []
        reference_date = on_date or date.today()
        if user["Role"] == "Client":
            if client_id is not None and client_id != user["ClientId"]:
                raise HTTPException(403, "Просмотр чужих данных запрещён.")
            clauses.append("c.ClientId=?")
            params.append(user["ClientId"])
        elif client_id is not None:
            clauses.append("c.ClientId=?")
            params.append(client_id)
        if number.strip():
            clauses.append("c.Number=?")
            params.append(number.strip())
        for column, value in (("c.AgentId", agent_id), ("c.InsuranceTypeId", insurance_type_id)):
            if value is not None:
                clauses.append(column + "=?")
                params.append(value)
        if status == "active":
            clauses.extend(("c.StartsOn<=?", "c.EndsOn>=?"))
            params.extend((reference_date, reference_date))
        elif status == "expired":
            clauses.append("c.EndsOn<?")
            params.append(reference_date)
        elif status == "upcoming":
            clauses.append("c.StartsOn>?")
            params.append(reference_date)
        result = all_rows(CONTRACT_SELECT + (" WHERE " + " AND ".join(clauses) if clauses else "") + " ORDER BY c.SignedOn DESC,c.ContractId DESC", params)
        for item in result:
            item["Status"] = "Ожидает начала" if item["StartsOn"] > reference_date else "Завершён" if item["EndsOn"] < reference_date else "Действует"
        return result

    def save_contract(payload, record_id=None):
        def check(cursor):
            if record_id is not None:
                cursor.execute("SELECT TOP 1 InsuranceCaseId FROM dbo.KROLIK_InsuranceCases WITH (UPDLOCK,HOLDLOCK) WHERE ContractId=? AND (OccurredOn<? OR OccurredOn>?)", record_id, payload.starts_on, payload.ends_on)
                if cursor.fetchone():
                    raise HTTPException(422, "Новые даты договора исключают уже зарегистрированный страховой случай.")
        return write_record("KROLIK_Contracts", "ContractId", payload.model_dump(by_alias=True), record_id, check)

    @app.get("/contracts/{record_id}", tags=["Договоры"])
    def get_contract(record_id: int, on_date: date | None = None, user=Depends(authenticated_user)):
        rows = all_rows(CONTRACT_SELECT + " WHERE c.ContractId=?", (record_id,))
        if not rows:
            raise HTTPException(404, "Договор не найден.")
        item = rows[0]
        if user["Role"] == "Client" and item["ClientId"] != user["ClientId"]:
            raise HTTPException(403, "Просмотр чужих данных запрещён.")
        reference_date = on_date or date.today()
        item["Status"] = "Ожидает начала" if item["StartsOn"] > reference_date else "Завершён" if item["EndsOn"] < reference_date else "Действует"
        return item

    @app.post("/contracts", status_code=201, tags=["Договоры"])
    def add_contract(payload: ContractInput, user=Depends(staff_user)):
        return save_contract(payload)

    @app.put("/contracts/{record_id}", tags=["Договоры"])
    def edit_contract(record_id: int, payload: ContractInput, user=Depends(staff_user)):
        return save_contract(payload, record_id)

    @app.get("/insurance-cases", tags=["Страховые случаи"])
    def cases(
        contract_id: int | None = Query(default=None, gt=0),
        client_id: int | None = Query(default=None, gt=0),
        has_payout: bool | None = None,
        user=Depends(authenticated_user),
    ):
        clauses, params = [], []
        if user["Role"] == "Client":
            if client_id is not None and client_id != user["ClientId"]:
                raise HTTPException(403, "Просмотр чужих данных запрещён.")
            clauses.append("c.ClientId=?")
            params.append(user["ClientId"])
        if contract_id is not None:
            clauses.append("i.ContractId=?")
            params.append(contract_id)
        if client_id is not None and user["Role"] != "Client":
            clauses.append("c.ClientId=?")
            params.append(client_id)
        if has_payout is not None:
            clauses.append("i.PayoutAmount>0" if has_payout else "i.PayoutAmount=0")
        return all_rows(CASE_SELECT + (" WHERE " + " AND ".join(clauses) if clauses else "") + " ORDER BY i.OccurredOn DESC,i.InsuranceCaseId DESC", params)

    def save_case(payload, record_id=None):
        contract_dates = {}

        def lock_contract(cursor):
            cursor.execute("SELECT StartsOn,EndsOn FROM dbo.KROLIK_Contracts WITH (UPDLOCK,HOLDLOCK) WHERE ContractId=?", payload.contract_id)
            contract = cursor.fetchone()
            if contract is None:
                raise HTTPException(422, "Договор не найден.")
            contract_dates["range"] = (contract[0], contract[1])

        def check(cursor):
            starts_on, ends_on = contract_dates["range"]
            if not starts_on <= payload.occurred_on <= ends_on:
                raise HTTPException(422, "Дата события должна входить в срок действия договора.")

        return write_record("KROLIK_InsuranceCases", "InsuranceCaseId", payload.model_dump(by_alias=True), record_id, check, lock_contract)

    @app.get("/insurance-cases/{record_id}", tags=["Страховые случаи"])
    def get_case(record_id: int, user=Depends(authenticated_user)):
        rows = all_rows(CASE_SELECT + " WHERE i.InsuranceCaseId=?", (record_id,))
        if not rows:
            raise HTTPException(404, "Страховой случай не найден.")
        if user["Role"] == "Client" and rows[0]["ClientId"] != user["ClientId"]:
            raise HTTPException(403, "Просмотр чужих данных запрещён.")
        return rows[0]

    @app.post("/insurance-cases", status_code=201, tags=["Страховые случаи"])
    def add_case(payload: CaseInput, user=Depends(staff_user)):
        return save_case(payload)

    @app.put("/insurance-cases/{record_id}", tags=["Страховые случаи"])
    def edit_case(record_id: int, payload: CaseInput, user=Depends(staff_user)):
        return save_case(payload, record_id)

    @app.get("/reports/payouts", tags=["Отчёты"])
    def report(start: date, end: date, user=Depends(staff_user)):
        if end < start:
            raise HTTPException(422, "Конец периода не может быть раньше начала.")
        items = all_rows(CASE_SELECT + " WHERE i.PaidOn>=? AND i.PaidOn<=? ORDER BY i.PaidOn,i.InsuranceCaseId", (start,end))
        return {"Rows": items, "Total": sum((item["PayoutAmount"] for item in items), Decimal("0")), "Start": start, "End": end}

    @app.get("/users", tags=["Пользователи"])
    def users(user=Depends(admin_user)):
        return all_rows(f"""SELECT u.UserId, u.Login, u.Role, u.ClientId, u.IsActive,
            CASE WHEN p.ClientId IS NULL THEN NULL ELSE {full_name_sql('p')} END AS ClientName
            FROM dbo.KROLIK_Users u LEFT JOIN dbo.KROLIK_Clients p ON p.ClientId = u.ClientId
            ORDER BY u.Login""")

    def save_user(payload, current_user, record_id=None):
        if record_id is None and not payload.password:
            raise HTTPException(422, "Задайте пароль новой учётной записи.")
        if record_id == current_user["UserId"] and (not payload.is_active or payload.role != "Admin"):
            raise HTTPException(422, "Нельзя отключить свою учётную запись или снять с неё роль администратора.")
        values = payload.model_dump(by_alias=True, exclude={"password"})
        if payload.password:
            values["PasswordHash"] = hash_password(payload.password)
        result = write_record("KROLIK_Users", "UserId", values, record_id)
        if record_id is not None and (payload.password or not payload.is_active or record_id != current_user["UserId"]):
            revoke_user_sessions(record_id)
        return result

    @app.post("/users", status_code=201, tags=["Пользователи"])
    def add_user(payload: UserInput, user=Depends(admin_user)):
        return save_user(payload, user)

    @app.put("/users/{record_id}", tags=["Пользователи"])
    def edit_user(record_id: int, payload: UserInput, user=Depends(admin_user)):
        return save_user(payload, user, record_id)

    def make_delete(table, key, dependency):
        def delete(record_id: int, user=Depends(dependency)):
            try:
                with connect() as connection:
                    cursor = connection.cursor()
                    cursor.execute(f"DELETE FROM dbo.{table} WHERE {key}=?", record_id)
                    if cursor.rowcount == 0:
                        raise HTTPException(404, "Запись не найдена.")
            except pyodbc.IntegrityError:
                raise HTTPException(409, "Запись используется в других разделах. Удаление запрещено.") from None
            return Response(status_code=204)
        return delete

    @app.delete("/insurance-cases/{record_id}", status_code=204, tags=["Страховые случаи"])
    def delete_case(record_id: int, user=Depends(staff_user)):
        try:
            with connect() as connection:
                cursor = connection.cursor()
                cursor.execute(
                    "SELECT PayoutAmount, PaidOn FROM dbo.KROLIK_InsuranceCases WITH (UPDLOCK, HOLDLOCK) WHERE InsuranceCaseId = ?",
                    record_id,
                )
                row = cursor.fetchone()
                if row is None:
                    raise HTTPException(404, "Запись не найдена.")
                if user["Role"] != "Admin" and (row[0] > 0 or row[1] is not None):
                    raise HTTPException(403, "Удаление страхового случая с произведённой выплатой доступно только администратору.")
                cursor.execute("DELETE FROM dbo.KROLIK_InsuranceCases WHERE InsuranceCaseId = ?", record_id)
        except pyodbc.IntegrityError:
            raise HTTPException(409, "Запись используется в других разделах. Удаление запрещено.") from None
        return Response(status_code=204)

    for path, table, key, dependency in [
        ("agents", "KROLIK_Agents", "AgentId", admin_user),
        ("insurance-types", "KROLIK_InsuranceTypes", "InsuranceTypeId", admin_user),
        ("contracts", "KROLIK_Contracts", "ContractId", admin_user),
    ]:
        app.add_api_route("/" + path + "/{record_id}", make_delete(table,key,dependency), methods=["DELETE"], status_code=204, name="delete_" + path)
