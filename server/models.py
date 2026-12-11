from datetime import date
import re

from pydantic import BaseModel, ConfigDict, Field, field_validator
from pydantic.alias_generators import to_pascal


def normalize_passport_part(value, expected_len, label):
    if not isinstance(value, str):
        return value
    cleaned = re.sub(r"\s+", "", value)
    if len(cleaned) != expected_len or not cleaned.isdigit():
        verb = "должна" if expected_len == 4 else "должен"
        raise ValueError(f"{label} {verb} состоять ровно из {expected_len} цифр.")
    return cleaned


def normalize_russian_phone(value):
    if not isinstance(value, str):
        return value
    text = value.strip()
    if not re.fullmatch(r"[0-9+\-\s()]+", text) or text.count("+") > 1 or ("+" in text and not text.startswith("+")):
        raise ValueError("Укажите российский номер телефона из 10 или 11 цифр, например +7 (999) 123-45-67.")
    digits = re.sub(r"\D", "", text)
    if text.startswith("+"):
        if len(digits) != 11 or not digits.startswith("7"):
            raise ValueError("Укажите российский номер телефона из 10 или 11 цифр, например +7 (999) 123-45-67.")
        body = digits[1:]
    elif len(digits) == 10:
        body = digits
    elif len(digits) == 11 and digits[0] in ("7", "8"):
        body = digits[1:]
    else:
        raise ValueError("Укажите российский номер телефона из 10 или 11 цифр, например +7 (999) 123-45-67.")
    return f"+7 ({body[:3]}) {body[3:6]}-{body[6:8]}-{body[8:10]}"


class ApiModel(BaseModel):
    model_config = ConfigDict(alias_generator=to_pascal, populate_by_name=True, extra="forbid")


class LoginRequest(ApiModel):
    login: str = Field(min_length=1, max_length=64)
    password: str = Field(min_length=1, max_length=1024)

    @field_validator("login")
    @classmethod
    def trim_login(cls, value):
        value = value.strip()
        if not value:
            raise ValueError("Введите логин.")
        return value


class ClientInput(ApiModel):
    last_name: str = Field(min_length=1, max_length=50)
    first_name: str = Field(min_length=1, max_length=50)
    middle_name: str | None = Field(default=None, max_length=50)
    birth_date: date
    passport_series: str = Field(min_length=1, max_length=10)
    passport_number: str = Field(min_length=1, max_length=20)
    address: str = Field(min_length=1, max_length=250)
    phone: str = Field(min_length=1, max_length=25)

    @field_validator("last_name", "first_name", "passport_series", "passport_number", "address", "phone", mode="before")
    @classmethod
    def required_text(cls, value):
        if isinstance(value, str):
            value = value.strip()
            if not value:
                raise ValueError("Заполните обязательное поле.")
        return value

    @field_validator("middle_name", mode="before")
    @classmethod
    def optional_text(cls, value):
        return (value.strip() or None) if isinstance(value, str) else value

    @field_validator("passport_series")
    @classmethod
    def check_passport_series(cls, value):
        return normalize_passport_part(value, 4, "Серия паспорта")

    @field_validator("passport_number")
    @classmethod
    def check_passport_number(cls, value):
        return normalize_passport_part(value, 6, "Номер паспорта")

    @field_validator("phone")
    @classmethod
    def check_phone(cls, value):
        return normalize_russian_phone(value)

    @field_validator("birth_date")
    @classmethod
    def birth_not_future(cls, value):
        if value > date.today():
            raise ValueError("Дата рождения не может быть в будущем.")
        return value
