"""Examples and descriptions for the existing API; no changes to route behavior."""
from copy import deepcopy

from fastapi.routing import APIRoute


CLIENT = dict(LastName="Учебный", FirstName="Клиент", MiddleName=None,
              BirthDate="2000-01-01", PassportSeries="4500", PassportNumber="123456",
              Address="Учебный адрес", Phone="+7 (900) 000-00-00")
AGENT = dict(LastName="Учебный", FirstName="Агент", MiddleName=None, Phone="+7 (900) 000-00-01")
CONTRACT = dict(Number="DEMO-2026-001", ClientId=1, AgentId=1, InsuranceTypeId=1,
                SignedOn="2026-01-01", StartsOn="2026-01-01", EndsOn="2027-01-01",
                CoverageAmount=100000)
CASE = dict(ContractId=1, OccurredOn="2026-01-02", Description="Учебное страховое событие",
            PayoutAmount=15000, PaidOn="2026-01-03")
USER = dict(Login="demo-client", Password="example-password", Role="Client", ClientId=1, IsActive=True)
PROFILE = dict(ClientId=1, **CLIENT)
CONTRACT_ROW = dict(ContractId=1, **CONTRACT, ClientName="Учебный Клиент",
                    AgentName="Учебный Агент", TypeName="Страхование имущества", Status="Действует")
CASE_ROW = dict(InsuranceCaseId=1, **CASE, ContractNumber=CONTRACT["Number"],
               ClientId=1, ClientName="Учебный Клиент")
USER_ROW = {key: value for key, value in USER.items() if key != "Password"}
USER_ROW["UserId"] = 1
USER_ROW["ClientName"] = "Учебный Клиент"

RESOURCES = {
    "clients": ("клиентов", "ClientId", CLIENT, PROFILE),
    "agents": ("агентов", "AgentId", AGENT, dict(AgentId=1, **AGENT, FullName="Учебный Агент", ContractsCount=1)),
    "insurance-types": ("видов страхования", "InsuranceTypeId", {"Name": "Страхование имущества"}, {"InsuranceTypeId": 1, "Name": "Страхование имущества"}),
    "contracts": ("договоров", "ContractId", CONTRACT, CONTRACT_ROW),
    "insurance-cases": ("страховых случаев", "InsuranceCaseId", CASE, CASE_ROW),
    "users": ("учётных записей", "UserId", USER, USER_ROW),
}


def error_response(description, detail, validation=False):
    example = {"detail": detail}
    properties = {"detail": {"type": "string"}}
    if validation:
        example["errors"] = [{"field": "LastName", "message": "Заполните обязательное поле."}]
        properties["errors"] = {"type": "array", "items": {"type": "object", "properties": {
            "field": {"type": "string"}, "message": {"type": "string"}}}}
    return {"description": description, "content": {"application/json": {
        "schema": {"type": "object", "required": ["detail"], "properties": properties}, "example": example}}}


def configure_api_docs(app):
    app.description = (
        "Информационно-справочная система “Страховая компания”. "
        "WPF и внешние приложения обращаются к общей базе MS SQL Server через этот REST API.\n\n"
        "**Вход:** выполните POST /auth/login, скопируйте поле Token, нажмите Authorize "
        "и вставьте сам токен. Используется случайный Bearer-токен сессии, срок действия - 8 часов. "
        "После выхода или перезапуска сервера нужен повторный вход.\n\n"
        "**Роли:** Admin управляет всеми разделами, справочниками и удалениями; Operator работает с клиентами, договорами, "
        "страховыми случаями и отчётом (может удалять только случаи без произведённой выплаты), но не меняет справочники агентов и видов страхования, не удаляет клиентов, договоры и выплаченные случаи, не управляет пользователями; Client только читает собственные "
        "сведения, договоры и случаи. Учётные записи создаёт администратор в POST /users; "
        "самостоятельная регистрация не предусмотрена.\n\n"
        "**Примеры учебные.** Идентификаторы необходимо заменить значениями своей базы. "
        "POST, PUT и DELETE изменяют данные. Даты передаются как YYYY-MM-DD, суммы - в рублях. "
        "Отчёт учитывает дату выплаты, обе границы периода включены."
    )
    for route in app.routes:
        if not isinstance(route, APIRoute):
            continue
        method = next(iter(route.methods))
        path = route.path
        resource = path.strip("/").split("/")[0]
        request = None
        response = None
        description = ""
        if resource in RESOURCES:
            noun, key, request_example, row = RESOURCES[resource]
            action = {"GET": "Получение", "POST": "Создание", "PUT": "Изменение", "DELETE": "Удаление"}[method]
            route.summary = f"{action} {noun}"
            if method == "GET":
                response = row if "{" in path else [row]
            elif method in ("POST", "PUT"):
                request = deepcopy(request_example)
                response = PROFILE if resource == "clients" else {key: 1}
                if resource == "users" and method == "PUT":
                    request.pop("Password")
            if resource == "users":
                description = "Доступно только Admin. Для Client обязательна ссылка ClientId; для сотрудников она равна null. Один клиент может иметь одну учётную запись. При создании пароль обязателен (от 8 до 1024 символов), при изменении его можно опустить для сохранения прежнего. Хеш пароля не возвращается."
            elif method != "GET" and resource in ("insurance-types", "agents"):
                description = "Доступно только Admin."
            elif method == "DELETE" and resource in ("clients", "contracts"):
                description = "Удаление доступно только Admin."
            elif method == "DELETE" and resource == "insurance-cases":
                description = "Оператор может удалить только случай без выплаты; удаление выплаченного случая доступно только Admin."
            elif method == "GET" and resource in ("clients", "contracts", "insurance-cases"):
                description = "Admin и Operator видят все записи. "
                if path == "/clients":
                    description += "Общий поиск недоступен Client. search ищет часть ФИО, contract_number - полный номер договора и возвращает его владельца. Оба условия объединяются через И. Пустые условия возвращают всех клиентов. При отсутствии совпадений возвращается пустой массив."
                else:
                    description += "Client может читать только собственные данные."
                if path == "/contracts":
                    description += " number - точный номер; status: active, expired, upcoming. on_date задаёт дату проверки состояния (по умолчанию сегодня); начало и окончание входят в срок действия."
                if path == "/contracts/{record_id}":
                    description += " Необязательный параметр on_date задаёт дату расчёта состояния договора (по умолчанию сегодня)."
                if path == "/insurance-cases":
                    description += " has_payout=true выбирает произведённые выплаты, false - случаи без выплаты; пропущенный параметр не ограничивает выборку."
            else:
                description = "Доступно Admin и Operator."
            if method == "DELETE":
                description += " При наличии зависимых записей удаление запрещено. Успешный ответ 204 не содержит тела."
            if resource == "contracts" and method in ("POST", "PUT"):
                description += " Номер уникален; страховая сумма положительна; заключение ≤ начало ≤ окончание. Новые даты не должны исключать уже зарегистрированные события."
            if resource == "insurance-cases" and method in ("POST", "PUT"):
                description += " Событие входит в срок договора и не находится в будущем. Без выплаты: PayoutAmount=0 и PaidOn=null; с выплатой: положительная сумма и дата между событием и сегодняшним днём."
        elif path == "/health":
            route.summary = "Проверка работы сервера"
            description = "Без авторизации. Не проверяет соединение с базой данных."
            response = {"Status": "ok"}
        elif path == "/auth/login":
            route.summary = "Вход в систему"
            description = "Без авторизации. Учётную запись предварительно создаёт администратор. Не более 10 попыток в минуту с одного адреса."
            request = {"Login": "demo-client", "Password": "example-password"}
            response = dict(Token="example-session-token", UserId=1, Login="demo-client", Role="Client", ClientId=1)
        elif path == "/auth/logout":
            route.summary = "Выход из системы"
            description = "Отзывает переданный Bearer-токен. Повторный выход допустим. Ответ 204 без тела."
        elif path == "/me":
            route.summary = "Текущая учётная запись"
            response = {key: USER_ROW[key] for key in ("UserId", "Login", "Role", "ClientId")}
        elif path == "/me/client":
            route.summary = "Собственная карточка клиента"
            description = "Только Client. Карточка определяется по учётной записи, идентификатор не передаётся."
            response = PROFILE
        elif path == "/reports/payouts":
            route.summary = "Отчёт о произведённых выплатах за период"
            description = "Admin и Operator. start и end - обязательные даты начала и окончания. Обе границы включены, отбор по PaidOn. При отсутствии выплат Rows=[], Total=0."
            response = dict(Rows=[CASE_ROW], Total=15000, Start="2026-01-01", End="2026-01-31")
        route.description = description
        responses = {}
        if path not in ("/health", "/auth/logout"):
            responses[503] = error_response("База данных недоступна или не настроена", "Не удалось подключиться к SQL-серверу.")
        if path not in ("/health", "/auth/logout"):
            if path == "/auth/login":
                responses[401] = error_response("Неверный логин, пароль или учётная запись отключена", "Неверный логин или пароль, либо учётная запись отключена.")
            else:
                responses[401] = error_response("Вход не выполнен, сессия истекла или учётная запись отключена", "Войдите в систему повторно.")
        if path not in ("/health", "/auth/login", "/auth/logout", "/me"):
            responses[403] = error_response("Недостаточно прав или запрошены чужие данные", "Операция недоступна текущей роли.")
        if "{" in path or path == "/me/client":
            responses[404] = error_response("Запись не найдена", "Запись не найдена.")
        if method in ("POST", "PUT", "DELETE") and resource in RESOURCES:
            if method == "DELETE":
                conflict_detail = "Клиент связан с договорами или учётной записью. Удаление запрещено." if resource == "clients" else "Запись используется в других разделах. Удаление запрещено."
                responses[409] = error_response("Запись связана с другими разделами", conflict_detail)
            else:
                responses[409] = error_response("Конфликт уникальности или связанных записей", "Проверьте уникальность значения и выбранные связанные записи.")
        if route.body_field is not None or route.dependant.query_params or route.dependant.path_params:
            responses[422] = error_response("Некорректные поля, даты или правила предметной области; errors присутствует при ошибке входных полей", "Проверьте заполнение полей.", validation=True)
        if path == "/auth/login":
            responses[429] = error_response("Превышено число попыток входа", "Слишком много попыток входа. Подождите минуту.")
        if response is not None:
            responses[route.status_code or 200] = {"description": "Операция выполнена", "content": {
                "application/json": {"example": deepcopy(response)}}}
        route.responses.update(responses)
        if request is not None:
            route.openapi_extra = {"requestBody": {"content": {"application/json": {
                "examples": {"Учебный пример": {"summary": "Замените значения данными своей базы", "value": request}}}}}}
    app.openapi_schema = None
