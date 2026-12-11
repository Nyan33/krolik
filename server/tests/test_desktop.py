"""Exercise the compiled WPF client against predictable HTTP data on Windows."""
from datetime import date
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import subprocess
import sys
from threading import Thread
from urllib.parse import parse_qs, urlsplit

import pytest

pytestmark = pytest.mark.skipif(
    sys.platform != "win32" or os.environ.get("KROLIK_RUN_DESKTOP_TESTS") != "1",
    reason="Desktop checks require Windows, a Release build and KROLIK_RUN_DESKTOP_TESTS=1",
)


def test_desktop_navigation_filters_and_card():
    requests = []
    profile = dict(ClientId=7, LastName="Учебный", FirstName="Клиент", MiddleName=None,
                   BirthDate="2000-01-01", Phone="+7 (900) 000-00-00", PassportSeries="4500",
                   PassportNumber="123456", Address="Учебный адрес")
    contract = dict(ContractId=11, ClientId=7, AgentId=3, InsuranceTypeId=5, Number="QA-1",
                    ClientName="Учебный Клиент", AgentName="Учебный агент", TypeName="Имущество",
                    StartsOn="2026-01-01", EndsOn="2026-12-31", SignedOn="2026-01-01",
                    CoverageAmount=100000, Status="Действует")
    cases = [dict(InsuranceCaseId=21, ContractId=11, ContractNumber="QA-1", ClientId=7,
                  ClientName="Учебный Клиент", OccurredOn="2026-01-02", Description="Учебное событие",
                  PayoutAmount=2500.50, PaidOn="2026-01-03"),
             dict(InsuranceCaseId=22, ContractId=11, ContractNumber="QA-1", ClientId=7,
                  ClientName="Учебный Клиент", OccurredOn="2026-01-04", Description="Без выплаты",
                  PayoutAmount=0, PaidOn=None)]

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            parsed = urlsplit(self.path)
            query = parse_qs(parsed.query)
            requests.append((parsed.path, query))
            if parsed.path == "/agents":
                result = [dict(AgentId=3, FullName="Учебный агент", Phone="+7 (900) 000-00-01", ContractsCount=1)]
            elif parsed.path == "/insurance-types":
                result = [dict(InsuranceTypeId=5, Name="Имущество")]
            elif parsed.path == "/users":
                result = [dict(UserId=1, Login="admin", Role="Admin", ClientId=None, IsActive=True, ClientName=None)]
            elif parsed.path in ("/clients/7", "/clients/8"):
                result = {**profile, "ClientId": int(parsed.path.rsplit("/", 1)[1])}
            elif parsed.path == "/clients":
                result = [profile] if query.get("contract_number", [""])[0] in ("", "QA-1") else []
            elif parsed.path == "/me/client":
                result = profile
            elif parsed.path == "/contracts/11":
                result = contract
            elif parsed.path in ("/insurance-cases/21", "/insurance-cases/22"):
                result = next(row for row in cases if row["InsuranceCaseId"] == int(parsed.path.rsplit("/", 1)[1]))
            elif parsed.path == "/contracts":
                if query.get("number") == ["FAIL"]:
                    body = json.dumps({"detail": "Учебная ошибка соединения"}).encode("utf-8")
                    self.send_response(503)
                    self.send_header("Content-Type", "application/json")
                    self.send_header("Content-Length", str(len(body)))
                    self.end_headers()
                    self.wfile.write(body)
                    return
                result = [] if query.get("client_id") == ["8"] or query.get("status") == ["expired"] else [contract]
            elif parsed.path == "/insurance-cases":
                result = [] if query.get("client_id") == ["8"] else [cases[0]] if query.get("has_payout") == ["true"] else cases
            else:
                self.send_error(404)
                return
            body = json.dumps(result, ensure_ascii=False).encode("utf-8")
            self.send_response(200)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def log_message(self, *args):
            pass

    tests = Path(__file__).parent
    assembly = tests.parents[1] / "krolik" / "bin" / "Release" / "krolik.exe"
    assert assembly.exists(), "Build the WPF Release configuration first"
    server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    thread = Thread(target=server.serve_forever, daemon=True)
    thread.start()
    try:
        args = [str(Path(os.environ["WINDIR"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"),
                "-NoProfile", "-STA", "-ExecutionPolicy", "Bypass", "-File", str(tests / "desktop_smoke.ps1"),
                "-ApiUrl", f"http://127.0.0.1:{server.server_port}/", "-AssemblyPath", str(assembly)]
        if os.environ.get("KROLIK_DESKTOP_OUTPUT"):
            args.extend(("-OutputDirectory", os.environ["KROLIK_DESKTOP_OUTPUT"]))
        result = subprocess.run(args, capture_output=True, timeout=90)
        assert result.returncode == 0, (result.stdout + result.stderr).decode("utf-8", errors="replace")
        assert any(path == "/contracts" and query.get("agent_id") == ["3"]
                   and query.get("insurance_type_id") == ["5"] and query.get("status") == ["active"]
                   and query.get("on_date") == [date.today().isoformat()] for path, query in requests)
        assert any(path == "/insurance-cases" and query.get("client_id") == ["7"] for path, query in requests)
        assert any(path == "/clients" and query.get("contract_number") == ["QA-1"]
                   and not query.get("search") for path, query in requests)
        assert any(path == "/clients" and query.get("contract_number") == ["QA"] for path, query in requests)
        assert any(path == "/contracts/11" for path, query in requests)
        assert any(path == "/insurance-cases/21" for path, query in requests)
    finally:
        server.shutdown()
        server.server_close()
        thread.join(timeout=5)
