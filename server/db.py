import os
import re
from contextlib import contextmanager
from pathlib import Path

import pyodbc

LOCAL_CONFIG_PATH = Path(__file__).with_name(".env.local")


class DatabaseConfigurationError(RuntimeError):
    pass


def database_error_info(error):
    args = getattr(error, "args", ())
    state = str(args[0]) if args and re.fullmatch(r"[A-Z0-9]{5}", str(args[0])) else "unknown"
    details = " ".join(str(value) for value in args)
    native_codes = sorted(set(re.findall(r"\((-?\d+)\)", details)))
    if "11001" in native_codes:
        message = "Не удаётся определить адрес SQL-сервера. Проверьте сеть и имя сервера в настройках подключения."
    elif state in ("28000",) or "18456" in native_codes:
        message = "SQL-сервер отклонил параметры подключения. Проверьте учётные данные базы данных."
    elif "4060" in native_codes:
        message = "Не удалось открыть выбранную базу данных. Проверьте её название и права доступа."
    elif state in ("IM002", "IM003"):
        message = "Не найден подходящий драйвер SQL Server. Проверьте установку Microsoft ODBC Driver 17."
    elif state in ("42S02", "42S22"):
        message = "Структура базы данных не соответствует приложению: отсутствует таблица или поле."
    elif state in ("HYT00", "HYT01"):
        message = "Истекло время подключения к SQL-серверу. Проверьте его доступность и сеть."
    elif state.startswith("08"):
        message = "Не удалось подключиться к SQL-серверу. Проверьте его доступность и параметры соединения."
    else:
        message = "Не удалось выполнить запрос к базе данных. Код SQLSTATE: " + state + "."
    return state, native_codes, message


def get_connection_string():
    connection_string = os.environ.get("KROLIK_SQL_CONNECTION_STRING", "").strip()
    if connection_string:
        return connection_string
    try:
        contents = LOCAL_CONFIG_PATH.read_text(encoding="utf-8-sig")
    except FileNotFoundError:
        contents = ""
    except OSError:
        raise DatabaseConfigurationError("Local database settings cannot be read") from None
    for line in contents.splitlines():
        key, separator, value = line.partition("=")
        if separator and key.strip() == "KROLIK_SQL_CONNECTION_STRING" and value.strip():
            return value.strip()
    raise DatabaseConfigurationError("Database settings are missing; run Configure-Database.ps1 once")


@contextmanager
def connect():
    connection_string = get_connection_string()
    connection = pyodbc.connect(connection_string, timeout=5, autocommit=False)
    try:
        yield connection
        connection.commit()
    except Exception:
        connection.rollback()
        raise
    finally:
        connection.close()


def rows_as_dicts(cursor):
    names = [column[0] for column in cursor.description]
    return [dict(zip(names, row)) for row in cursor.fetchall()]
