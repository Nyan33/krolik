"""Check that documentation describes the actual wire format and available operations."""
from fastapi.testclient import TestClient

import main


def test_openapi_examples_and_errors_match_real_responses():
    with TestClient(main.app) as api:
        response = api.get("/openapi.json")
        assert response.status_code == 200
        paths = response.json()["paths"]
        assert "самостоятельная регистрация не предусмотрена" in response.json()["info"]["description"]
        for path, methods in paths.items():
            for method, operation in methods.items():
                assert operation["summary"]
                if method in ("post", "put") and path != "/auth/logout":
                    examples = operation["requestBody"]["content"]["application/json"]["examples"]
                    assert examples
                if path != "/health" and path != "/auth/logout":
                    assert "401" in operation["responses"]
                if method == "delete" or path == "/auth/logout":
                    assert "content" not in operation["responses"]["204"]
        parameters = {item["name"]: item for item in paths["/clients"]["get"]["parameters"]}
        assert parameters["contract_number"]["schema"]["maxLength"] == 50
        assert "Точный" in parameters["contract_number"]["description"]
        create = paths["/contracts"]["post"]["responses"]["201"]
        assert create["content"]["application/json"]["example"] == {"ContractId": 1}
        assert "429" in paths["/auth/login"]["post"]["responses"]
        assert "Password" not in str(paths["/users"]["get"]["responses"]["200"])
        error = api.get("/clients").json()
        schema = paths["/clients"]["get"]["responses"]["401"]["content"]["application/json"]["schema"]
        assert set(schema["required"]) <= set(error)
