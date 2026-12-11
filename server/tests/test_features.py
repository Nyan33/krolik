from datetime import date, timedelta
import pytest
from pydantic import ValidationError
from features import ContractInput, CaseInput, UserInput, AgentInput, TypeInput


def contract():
    return dict(Number="DEMO-1",ClientId=1,AgentId=1,InsuranceTypeId=1,
                SignedOn="2026-01-01",StartsOn="2026-01-01",EndsOn="2026-12-31",CoverageAmount="100000.00")


@pytest.mark.parametrize("field,value",[("EndsOn","2025-12-31"),("StartsOn","2025-12-31"),("CoverageAmount",0),("CoverageAmount","1.001"),("ClientId",0),("Number"," ")])
def test_invalid_contract(field,value):
    data=contract(); data[field]=value
    with pytest.raises(ValidationError): ContractInput.model_validate(data)


def test_valid_contract():
    assert ContractInput.model_validate(contract()).coverage_amount == 100000


@pytest.mark.parametrize("amount,paid",[("100",None),("0","2026-01-10"),("-1",None),("10","2025-12-31")])
def test_inconsistent_payout(amount,paid):
    with pytest.raises(ValidationError):
        CaseInput.model_validate(dict(ContractId=1,OccurredOn="2026-01-01",Description="Тест",PayoutAmount=amount,PaidOn=paid))


def test_future_case_rejected():
    with pytest.raises(ValidationError):
        CaseInput.model_validate(dict(ContractId=1,OccurredOn=(date.today()+timedelta(days=1)).isoformat(),Description="Тест"))


@pytest.mark.parametrize("role,client_id",[("Client",None),("Admin",1),("Operator",1),("Unknown",None)])
def test_invalid_role_link(role,client_id):
    with pytest.raises(ValidationError): UserInput.model_validate(dict(Login="test",Role=role,ClientId=client_id))


def test_existing_password_can_be_preserved():
    assert UserInput.model_validate(dict(Login="test",Role="Admin")).password is None


def test_reference_names_cannot_be_blank():
    with pytest.raises(ValidationError): TypeInput.model_validate(dict(Name="  "))
    with pytest.raises(ValidationError): AgentInput.model_validate(dict(LastName=" ",FirstName="Имя",Phone="+7 (999) 123-45-67"))


def test_agent_middle_name_whitespace_and_phone_normalization():
    agent = AgentInput.model_validate(dict(LastName="Иванов", FirstName="Иван", MiddleName="   ", Phone="89991234567"))
    assert agent.middle_name is None
    assert agent.phone == "+7 (999) 123-45-67"


@pytest.mark.parametrize("bad_phone", ["123", "+89991234567", "+1 (999) 123-45-67", "abc"])
def test_agent_invalid_phone_rejected(bad_phone):
    with pytest.raises(ValidationError):
        AgentInput.model_validate(dict(LastName="Иванов", FirstName="Иван", Phone=bad_phone))
