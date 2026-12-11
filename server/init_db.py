import argparse
import getpass
from pathlib import Path

from db import connect
from security import hash_password


def main():
    parser = argparse.ArgumentParser(description="Создание таблиц KROLIK_ без изменения остальных таблиц базы.")
    parser.add_argument("--create-admin", action="store_true", help="Создать администратора после подготовки таблиц")
    args = parser.parse_args()
    sql = (Path(__file__).resolve().parents[1] / "database" / "001_create_tables.sql").read_text(encoding="utf-8")
    with connect() as connection:
        cursor = connection.cursor()
        cursor.execute(sql)
        while cursor.nextset():
            pass
    print("Таблицы KROLIK_ подготовлены.")
    if not args.create_admin:
        return
    login = input("Логин администратора: ").strip()
    if not 1 <= len(login) <= 64:
        raise ValueError("Логин должен содержать от 1 до 64 символов.")
    password = getpass.getpass("Пароль: ")
    repeated = getpass.getpass("Повторите пароль: ")
    if len(password) < 8 or len(password) > 1024 or password != repeated:
        raise ValueError("Пароли должны совпадать и содержать от 8 до 1024 символов.")
    with connect() as connection:
        cursor = connection.cursor()
        cursor.execute("SELECT UserId FROM dbo.KROLIK_Users WHERE Login = ?", login)
        if cursor.fetchone():
            raise ValueError("Учётная запись уже существует. Её пароль не изменён.")
        cursor.execute("INSERT INTO dbo.KROLIK_Users (Login, PasswordHash, Role, ClientId) VALUES (?, ?, N'Admin', NULL)", login, hash_password(password))
    print("Учётная запись администратора создана.")


if __name__ == "__main__":
    main()
