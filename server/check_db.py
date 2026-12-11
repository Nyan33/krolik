"""Read-only connection diagnostics. Never prints connection strings or passwords."""
import sys

import pyodbc

from db import DatabaseConfigurationError, connect, database_error_info, get_connection_string


def main():
    try:
        get_connection_string()
        print("Database settings: found", flush=True)
        with connect() as connection:
            cursor = connection.cursor()
            cursor.execute("SELECT 1")
            cursor.fetchone()
            print("SQL connection: OK", flush=True)
            cursor.execute("SELECT name FROM sys.tables WHERE schema_id=SCHEMA_ID('dbo') AND name LIKE 'KROLIK[_]%'")
            present = {row[0].lower() for row in cursor.fetchall()}
            expected = {"KROLIK_Clients", "KROLIK_Agents", "KROLIK_InsuranceTypes", "KROLIK_Contracts", "KROLIK_InsuranceCases", "KROLIK_Users"}
            missing = sorted(name for name in expected if name.lower() not in present)
            if missing:
                print("Missing tables: " + ", ".join(missing), flush=True)
                return 2
            print("Required tables: OK", flush=True)
        return 0
    except DatabaseConfigurationError:
        print("Database settings: missing or unreadable. Run Configure-Database.ps1.", flush=True)
        return 1
    except pyodbc.Error as error:
        state, native_codes, message = database_error_info(error)
        print("SQLSTATE: " + state, flush=True)
        print("Native codes: " + (", ".join(native_codes) or "none"), flush=True)
        print(message, flush=True)
        return 1


if __name__ == "__main__":
    sys.exit(main())
