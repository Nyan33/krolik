# Krolik - Страховая компания

Настольное приложение для учёта клиентов, страховых агентов, договоров, страховых случаев и выплат. Карточка клиента показывает связанные договоры и случаи. Списки поддерживают поиск и фильтры, отчёт о выплатах выгружается в CSV.

Клиент написан на C# с WPF, сервер - на Python с FastAPI, данные хранятся в Microsoft SQL Server. Администратор управляет пользователями и справочниками, оператор ведёт учёт, клиент просматривает собственные данные.

## Требования

- Windows, Visual Studio с компонентом «Разработка классических приложений .NET» и пакетом разработчика .NET Framework 4.7.2.
- Python 3.11.
- SQL Server и существующая база данных, доступная пользователю приложения.
- Microsoft ODBC Driver 17 или 18 for SQL Server.

## Сервер и база данных

Откройте PowerShell в папке `server`:

```powershell
py -3.11 -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements.txt
.\Configure-Database.ps1
.\.venv\Scripts\python.exe check_db.py
.\.venv\Scripts\python.exe init_db.py --create-admin
.\Start-Server.ps1
```

`Configure-Database.ps1` запрашивает параметры подключения и сохраняет их в локальный `server/.env.local`. Для входа в SQL Server от имени Windows используйте `Configure-Database.ps1 -IntegratedSecurity`. Для драйвера 18 укажите `-Driver 'ODBC Driver 18 for SQL Server'`.

`init_db.py` создаёт таблицы с префиксом `KROLIK_` из `database/001_create_tables.sql`. При первом запуске задайте логин и пароль администратора. Готовых учётных записей в репозитории нет. Переменная `KROLIK_SQL_CONNECTION_STRING`, если задана, имеет приоритет над локальным файлом.

Сервер слушает `http://127.0.0.1:8000`. Описание API доступно по адресу `http://127.0.0.1:8000/docs`. Настройка SQL использует `TrustServerCertificate=Yes` для учебного окружения; перед размещением на другом компьютере настройте доверенный сертификат и защиту сетевого соединения.

## Сборка и запуск клиента

Откройте `krolik/krolik.csproj` в Visual Studio и соберите конфигурацию **Release**. Запустите `krolik/bin/Release/krolik.exe` после запуска сервера. Адрес API задаётся параметром `ApiBaseUrl` в `krolik/App.config`; у собранного приложения - в `krolik.exe.config` рядом с исполняемым файлом.

Из Developer PowerShell for Visual Studio можно собрать проект командой из корня репозитория:

```powershell
msbuild .\krolik\krolik.csproj /p:Configuration=Release
```

## Проверки

В папке `server` установите дополнительные зависимости и запустите проверки моделей, паролей, сеансов, настроек и маршрутов:

```powershell
.\.venv\Scripts\python.exe -m pip install -r requirements-dev.txt
$env:KROLIK_RUN_HTTP_TESTS = '1'
.\.venv\Scripts\python.exe -m pytest -q
```

Для сценариев с настоящей базой задайте `KROLIK_RUN_SQL_TESTS=1` и настройте отдельную тестовую базу с таблицами `KROLIK_`. Эти сценарии создают учебные записи в транзакции и откатывают её. Для проверки окон на Windows сначала соберите Release и задайте `KROLIK_RUN_DESKTOP_TESTS=1`. Настольный сценарий использует локальный HTTP-сервер с подготовленными ответами.

## Структура

- `krolik/` - проект WPF и ресурсы интерфейса.
- `server/` - API, настройка подключения и тесты.
- `database/` - скрипт создания таблиц.
