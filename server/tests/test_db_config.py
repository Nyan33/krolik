import pytest
import db


@pytest.fixture
def local_config(tmp_path, monkeypatch):
    monkeypatch.delenv("KROLIK_SQL_CONNECTION_STRING", raising=False)
    path = tmp_path / ".env.local"
    monkeypatch.setattr(db, "LOCAL_CONFIG_PATH", path)
    return path


def test_local_settings_survive_a_fresh_environment(local_config):
    local_config.write_text("# local settings\nKROLIK_SQL_CONNECTION_STRING=DRIVER={SQL Server};SERVER=example;PWD={a=b;c};\n", encoding="utf-8-sig")
    assert db.get_connection_string() == "DRIVER={SQL Server};SERVER=example;PWD={a=b;c};"


def test_environment_overrides_local_file(local_config, monkeypatch):
    local_config.write_text("KROLIK_SQL_CONNECTION_STRING=local", encoding="utf-8")
    monkeypatch.setenv("KROLIK_SQL_CONNECTION_STRING", "from-environment")
    assert db.get_connection_string() == "from-environment"


def test_missing_settings_are_reported_without_secrets(local_config):
    with pytest.raises(db.DatabaseConfigurationError):
        db.get_connection_string()


def test_unknown_setting_is_not_used_as_connection(local_config):
    local_config.write_text("OTHER_KEY=unexpected\n", encoding="utf-8")
    with pytest.raises(db.DatabaseConfigurationError):
        db.get_connection_string()


@pytest.mark.parametrize("state,detail,expected", [
    ("08001", "TCP: host unknown (11001)", "определить адрес"),
    ("28000", "login failed (18456)", "учётные данные"),
    ("42000", "database unavailable (4060)", "открыть выбранную базу"),
    ("IM002", "driver missing", "драйвер"),
    ("42S02", "table missing", "отсутствует таблица"),
    ("HYT00", "timeout", "Истекло время"),
    ("08001", "network failure", "подключиться к SQL"),
])
def test_database_errors_are_classified(state, detail, expected):
    sqlstate, codes, message = db.database_error_info(Exception(state, detail))
    assert sqlstate == state
    assert expected in message


def test_diagnostics_do_not_repeat_credentials():
    state, codes, message = db.database_error_info(Exception("08001", "PWD=hidden-secret; network failure"))
    assert "hidden-secret" not in message
