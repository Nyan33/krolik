import logging
import time
from collections import defaultdict, deque
from threading import Lock

import pyodbc
from fastapi import Depends, FastAPI, HTTPException, Query, Request, Response
from fastapi.exceptions import RequestValidationError
from fastapi.responses import JSONResponse
from fastapi.security import HTTPAuthorizationCredentials, HTTPBearer

from db import DatabaseConfigurationError, connect, database_error_info, rows_as_dicts
from models import ClientInput, LoginRequest
from security import create_session, hash_password, revoke_session, session_user_id, verify_password

app = FastAPI(title="KROLIK - Страховая компания", version="0.1.0")
bearer = HTTPBearer(auto_error=False)
logger = logging.getLogger("krolik")
CLIENT_COLUMNS = "ClientId, LastName, FirstName, MiddleName, BirthDate, PassportSeries, PassportNumber, Address, Phone"
FIELD_LABELS = {
    "LastName": "Фамилия",
    "FirstName": "Имя",
    "MiddleName": "Отчество",
    "BirthDate": "Дата рождения",
    "PassportSeries": "Серия паспорта",
    "PassportNumber": "Номер паспорта",
    "Address": "Адрес",
    "Phone": "Телефон",
    "Number": "Номер договора",
    "ClientId": "Клиент",
    "AgentId": "Агент",
    "InsuranceTypeId": "Вид страхования",
    "SignedOn": "Дата заключения",
    "StartsOn": "Начало действия",
    "EndsOn": "Окончание действия",
    "CoverageAmount": "Страховая сумма",
    "ContractId": "Договор",
    "OccurredOn": "Дата события",
    "Description": "Описание события",
    "PayoutAmount": "Сумма выплаты",
    "PaidOn": "Дата выплаты",
    "Login": "Логин",
    "Password": "Пароль",
    "Role": "Роль",
    "Name": "Название",
}
_dummy_password_hash = hash_password("invalid-login-timing-placeholder")
_login_attempts = defaultdict(deque)
_login_lock = Lock()


@app.exception_handler(pyodbc.Error)
async def database_error(request, error):
    # Never return a connection string or a database exception to the client.
    state, native_codes, message = database_error_info(error)
    logger.warning("Database request failed: SQLSTATE=%s; native codes=%s", state, ",".join(native_codes) or "none")
    return JSONResponse(status_code=503, content={"detail": message})


@app.exception_handler(DatabaseConfigurationError)
async def configuration_error(request, error):
    logger.warning("Server configuration error (%s)", type(error).__name__)
    return JSONResponse(status_code=503, content={"detail": "Настройки базы данных отсутствуют. Запустите Start-Server.ps1 из папки server."})


@app.exception_handler(RequestValidationError)
async def validation_error(request, error):
    errors = [{"field": ".".join(map(str, item["loc"][1:])), "message": item["msg"]} for item in error.errors()]
    message = "Проверьте заполнение полей и допустимую длину значений."
    if errors:
        field_name = FIELD_LABELS.get(errors[0]["field"], errors[0]["field"])
        prefix = f"{field_name}: " if field_name else ""
        message += " " + prefix + errors[0]["message"].removeprefix("Value error, ")
    return JSONResponse(status_code=422, content={"detail": message, "errors": errors})


def authenticated_user(credentials: HTTPAuthorizationCredentials = Depends(bearer)):
    user_id = session_user_id(credentials.credentials) if credentials else None
    if user_id is None:
        raise HTTPException(401, "Войдите в систему повторно.", headers={"WWW-Authenticate": "Bearer"})
    with connect() as connection:
        cursor = connection.cursor()
        cursor.execute("SELECT UserId, Login, Role, ClientId FROM dbo.KROLIK_Users WHERE UserId = ? AND IsActive = 1", user_id)
        users = rows_as_dicts(cursor)
    if not users:
        raise HTTPException(401, "Учётная запись недоступна.")
    return users[0]


def staff_user(user=Depends(authenticated_user)):
    if user["Role"] not in ("Admin", "Operator"):
        raise HTTPException(403, "Операция доступна только сотруднику.")
    return user


def admin_user(user=Depends(authenticated_user)):
    if user["Role"] != "Admin":
        raise HTTPException(403, "Операция доступна только администратору.")
    return user


def restrict_client(user, client_id):
    if user["Role"] == "Client" and user["ClientId"] != client_id:
        raise HTTPException(403, "Просмотр чужих данных запрещён.")


def _prune_login_attempts(now):
    for key in list(_login_attempts):
        attempts = _login_attempts[key]
        while attempts and attempts[0] <= now - 60:
            attempts.popleft()
        if not attempts:
            del _login_attempts[key]


def check_login_rate(request):
    address = request.client.host if request.client else "local"
    now = time.monotonic()
    with _login_lock:
        _prune_login_attempts(now)
        attempts = _login_attempts.get(address)
        if attempts and len(attempts) >= 10:
            raise HTTPException(429, "Слишком много попыток входа. Подождите минуту.")
    return address


@app.get("/health", tags=["Состояние"])
def health():
    return {"Status": "ok"}


@app.post("/auth/login", tags=["Вход"])
def login(payload: LoginRequest, request: Request):
    address = check_login_rate(request)
    with connect() as connection:
        cursor = connection.cursor()
        cursor.execute("SELECT UserId, Login, PasswordHash, Role, ClientId, IsActive FROM dbo.KROLIK_Users WHERE Login = ?", payload.login)
        users = rows_as_dicts(cursor)
    user = users[0] if users else None
    valid_password = verify_password(payload.password, user["PasswordHash"] if user else _dummy_password_hash)
    if user is None or not valid_password or not user["IsActive"]:
        with _login_lock:
            now = time.monotonic()
            _prune_login_attempts(now)
            _login_attempts[address].append(now)
        raise HTTPException(401, "Неверный логин или пароль, либо учётная запись отключена.")
    with _login_lock:
        _login_attempts.pop(address, None)
    return {"Token": create_session(user["UserId"]), "UserId": user["UserId"], "Login": user["Login"], "Role": user["Role"], "ClientId": user["ClientId"]}


@app.post("/auth/logout", status_code=204, tags=["Вход"])
def logout(credentials: HTTPAuthorizationCredentials = Depends(bearer)):
    if credentials:
        revoke_session(credentials.credentials)
    return Response(status_code=204)


@app.get("/me", tags=["Вход"])
def me(user=Depends(authenticated_user)):
    return user


@app.get("/me/client", tags=["Клиенты"])
def my_client(user=Depends(authenticated_user)):
    if user["Role"] != "Client" or user["ClientId"] is None:
        raise HTTPException(403, "Учётная запись не является клиентской.")
    return get_client(user["ClientId"], user)


@app.get("/clients", tags=["Клиенты"])
def list_clients(
    search: str = Query(default="", max_length=150, description="Часть ФИО клиента; символы %, _ и [ ищутся буквально."),
    contract_number: str = Query(default="", max_length=50, description="Точный номер договора. Если задано также ФИО, применяются оба условия."),
    user=Depends(staff_user),
):
    # Escape LIKE metacharacters so text such as '%' is searched literally.
    pattern = "%" + search.strip().replace("~", "~~").replace("%", "~%").replace("_", "~_").replace("[", "~[") + "%"
    clauses = ["CONCAT(LastName, N' ', FirstName, N' ', COALESCE(MiddleName, N'')) LIKE ? ESCAPE N'~'"]
    parameters = [pattern]
    if contract_number.strip():
        clauses.append("EXISTS (SELECT 1 FROM dbo.KROLIK_Contracts c WHERE c.ClientId = p.ClientId AND c.Number = ?)")
        parameters.append(contract_number.strip())
    with connect() as connection:
        cursor = connection.cursor()
        cursor.execute(
            f"SELECT {CLIENT_COLUMNS} FROM dbo.KROLIK_Clients p WHERE {' AND '.join(clauses)} ORDER BY LastName, FirstName, ClientId",
            *parameters,
        )
        return rows_as_dicts(cursor)


@app.get("/clients/{client_id}", tags=["Клиенты"])
def get_client(client_id: int, user=Depends(authenticated_user)):
    restrict_client(user, client_id)
    with connect() as connection:
        cursor = connection.cursor()
        cursor.execute(f"SELECT {CLIENT_COLUMNS} FROM dbo.KROLIK_Clients WHERE ClientId = ?", client_id)
        clients = rows_as_dicts(cursor)
    if not clients:
        raise HTTPException(404, "Клиент не найден.")
    return clients[0]


@app.post("/clients", status_code=201, tags=["Клиенты"])
def create_client(payload: ClientInput, user=Depends(staff_user)):
    try:
        with connect() as connection:
            cursor = connection.cursor()
            cursor.execute(
                "SELECT TOP 1 ClientId FROM dbo.KROLIK_Clients WITH (UPDLOCK, HOLDLOCK) WHERE PassportSeries = ? AND PassportNumber = ?",
                payload.passport_series, payload.passport_number,
            )
            if cursor.fetchone() is not None:
                raise HTTPException(409, "Клиент с такими серией и номером паспорта уже существует.")
            cursor.execute(
                "INSERT INTO dbo.KROLIK_Clients (LastName, FirstName, MiddleName, BirthDate, PassportSeries, PassportNumber, Address, Phone) OUTPUT INSERTED.ClientId VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                payload.last_name, payload.first_name, payload.middle_name, payload.birth_date,
                payload.passport_series, payload.passport_number, payload.address, payload.phone,
            )
            client_id = cursor.fetchone()[0]
    except pyodbc.IntegrityError:
        raise HTTPException(409, "Клиент с такими серией и номером паспорта уже существует.") from None
    return {"ClientId": client_id, **payload.model_dump(by_alias=True)}


@app.put("/clients/{client_id}", tags=["Клиенты"])
def update_client(client_id: int, payload: ClientInput, user=Depends(staff_user)):
    try:
        with connect() as connection:
            cursor = connection.cursor()
            cursor.execute(
                "SELECT TOP 1 ClientId FROM dbo.KROLIK_Clients WITH (UPDLOCK, HOLDLOCK) WHERE PassportSeries = ? AND PassportNumber = ? AND ClientId <> ?",
                payload.passport_series, payload.passport_number, client_id,
            )
            if cursor.fetchone() is not None:
                raise HTTPException(409, "Клиент с такими серией и номером паспорта уже существует.")
            cursor.execute(
                "UPDATE dbo.KROLIK_Clients SET LastName = ?, FirstName = ?, MiddleName = ?, BirthDate = ?, PassportSeries = ?, PassportNumber = ?, Address = ?, Phone = ? WHERE ClientId = ?",
                payload.last_name, payload.first_name, payload.middle_name, payload.birth_date,
                payload.passport_series, payload.passport_number, payload.address, payload.phone, client_id,
            )
            if cursor.rowcount == 0:
                raise HTTPException(404, "Клиент не найден.")
    except pyodbc.IntegrityError:
        raise HTTPException(409, "Клиент с такими серией и номером паспорта уже существует.") from None
    return {"ClientId": client_id, **payload.model_dump(by_alias=True)}


@app.delete("/clients/{client_id}", status_code=204, tags=["Клиенты"])
def delete_client(client_id: int, user=Depends(admin_user)):
    try:
        with connect() as connection:
            cursor = connection.cursor()
            cursor.execute("DELETE FROM dbo.KROLIK_Clients WHERE ClientId = ?", client_id)
            if cursor.rowcount == 0:
                raise HTTPException(404, "Клиент не найден.")
    except pyodbc.IntegrityError:
        raise HTTPException(409, "Клиент связан с договорами или учётной записью. Удаление запрещено.") from None
    return Response(status_code=204)


from features import register_features
register_features(app, authenticated_user, staff_user, admin_user)

from api_docs import configure_api_docs
configure_api_docs(app)
