import base64
import hashlib
import hmac
import secrets
import threading
import time

ITERATIONS = 600_000
SESSION_SECONDS = 8 * 60 * 60
_sessions = {}
_lock = threading.Lock()


def hash_password(password):
    salt = secrets.token_bytes(16)
    digest = hashlib.pbkdf2_hmac("sha256", password.encode("utf-8"), salt, ITERATIONS)
    return "pbkdf2_sha256${}${}${}".format(
        ITERATIONS, base64.b64encode(salt).decode(), base64.b64encode(digest).decode()
    )


def verify_password(password, encoded):
    try:
        algorithm, count, salt, digest = encoded.split("$")
        if algorithm != "pbkdf2_sha256" or not 1 <= int(count) <= 2_000_000:
            return False
        actual = hashlib.pbkdf2_hmac(
            "sha256", password.encode("utf-8"), base64.b64decode(salt, validate=True), int(count)
        )
        return hmac.compare_digest(actual, base64.b64decode(digest, validate=True))
    except (ValueError, TypeError):
        return False


def create_session(user_id):
    now = time.time()
    token = secrets.token_urlsafe(32)
    with _lock:
        for expired in [key for key, value in _sessions.items() if value[1] <= now]:
            _sessions.pop(expired, None)
        _sessions[token] = (user_id, now + SESSION_SECONDS)
    return token


def session_user_id(token):
    with _lock:
        value = _sessions.get(token)
        if value is None:
            return None
        if value[1] <= time.time():
            _sessions.pop(token, None)
            return None
        return value[0]


def revoke_session(token):
    with _lock:
        _sessions.pop(token, None)


def revoke_user_sessions(user_id):
    with _lock:
        tokens = [token for token, value in _sessions.items() if value[0] == user_id]
        for token in tokens:
            _sessions.pop(token, None)
