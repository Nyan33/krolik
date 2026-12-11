SET XACT_ABORT ON;

IF OBJECT_ID(N'dbo.KROLIK_Clients', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.KROLIK_Clients (
        ClientId INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_KROLIK_Clients PRIMARY KEY,
        LastName NVARCHAR(50) NOT NULL,
        FirstName NVARCHAR(50) NOT NULL,
        MiddleName NVARCHAR(50) NULL,
        BirthDate DATE NOT NULL,
        PassportSeries NVARCHAR(10) NOT NULL,
        PassportNumber NVARCHAR(20) NOT NULL,
        Address NVARCHAR(250) NOT NULL,
        Phone NVARCHAR(25) NOT NULL,
        CONSTRAINT CK_KROLIK_Clients_Required CHECK (
            LEN(LTRIM(RTRIM(LastName))) > 0 AND LEN(LTRIM(RTRIM(FirstName))) > 0
            AND LEN(LTRIM(RTRIM(PassportSeries))) > 0 AND LEN(LTRIM(RTRIM(PassportNumber))) > 0
            AND LEN(LTRIM(RTRIM(Address))) > 0 AND LEN(LTRIM(RTRIM(Phone))) > 0),
        CONSTRAINT UQ_KROLIK_Clients_Passport UNIQUE (PassportSeries, PassportNumber)
    );
END;

IF OBJECT_ID(N'dbo.KROLIK_Agents', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.KROLIK_Agents (
        AgentId INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_KROLIK_Agents PRIMARY KEY,
        LastName NVARCHAR(50) NOT NULL,
        FirstName NVARCHAR(50) NOT NULL,
        MiddleName NVARCHAR(50) NULL,
        Phone NVARCHAR(25) NOT NULL,
        CONSTRAINT CK_KROLIK_Agents_Required CHECK (
            LEN(LTRIM(RTRIM(LastName))) > 0 AND LEN(LTRIM(RTRIM(FirstName))) > 0
            AND LEN(LTRIM(RTRIM(Phone))) > 0)
    );
END;

IF OBJECT_ID(N'dbo.KROLIK_InsuranceTypes', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.KROLIK_InsuranceTypes (
        InsuranceTypeId INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_KROLIK_InsuranceTypes PRIMARY KEY,
        Name NVARCHAR(100) NOT NULL CONSTRAINT UQ_KROLIK_InsuranceTypes_Name UNIQUE,
        CONSTRAINT CK_KROLIK_InsuranceTypes_Name CHECK (LEN(LTRIM(RTRIM(Name))) > 0)
    );
END;

IF OBJECT_ID(N'dbo.KROLIK_Contracts', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.KROLIK_Contracts (
        ContractId INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_KROLIK_Contracts PRIMARY KEY,
        Number NVARCHAR(50) NOT NULL CONSTRAINT UQ_KROLIK_Contracts_Number UNIQUE,
        ClientId INT NOT NULL CONSTRAINT FK_KROLIK_Contracts_Clients REFERENCES dbo.KROLIK_Clients(ClientId),
        AgentId INT NOT NULL CONSTRAINT FK_KROLIK_Contracts_Agents REFERENCES dbo.KROLIK_Agents(AgentId),
        InsuranceTypeId INT NOT NULL CONSTRAINT FK_KROLIK_Contracts_InsuranceTypes REFERENCES dbo.KROLIK_InsuranceTypes(InsuranceTypeId),
        SignedOn DATE NOT NULL,
        StartsOn DATE NOT NULL,
        EndsOn DATE NOT NULL,
        CoverageAmount DECIMAL(18,2) NOT NULL,
        CONSTRAINT CK_KROLIK_Contracts_Number CHECK (LEN(LTRIM(RTRIM(Number))) > 0),
        CONSTRAINT CK_KROLIK_Contracts_Dates CHECK (StartsOn >= SignedOn AND EndsOn >= StartsOn),
        CONSTRAINT CK_KROLIK_Contracts_Coverage CHECK (CoverageAmount > 0)
    );
    CREATE INDEX IX_KROLIK_Contracts_ClientId ON dbo.KROLIK_Contracts(ClientId);
    CREATE INDEX IX_KROLIK_Contracts_AgentId ON dbo.KROLIK_Contracts(AgentId);
    CREATE INDEX IX_KROLIK_Contracts_InsuranceTypeId ON dbo.KROLIK_Contracts(InsuranceTypeId);
END;

IF OBJECT_ID(N'dbo.KROLIK_InsuranceCases', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.KROLIK_InsuranceCases (
        InsuranceCaseId INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_KROLIK_InsuranceCases PRIMARY KEY,
        ContractId INT NOT NULL CONSTRAINT FK_KROLIK_InsuranceCases_Contracts REFERENCES dbo.KROLIK_Contracts(ContractId),
        OccurredOn DATE NOT NULL,
        Description NVARCHAR(1000) NOT NULL,
        PayoutAmount DECIMAL(18,2) NOT NULL CONSTRAINT DF_KROLIK_InsuranceCases_Payout DEFAULT 0,
        PaidOn DATE NULL,
        CONSTRAINT CK_KROLIK_InsuranceCases_Description CHECK (LEN(LTRIM(RTRIM(Description))) > 0),
        CONSTRAINT CK_KROLIK_InsuranceCases_Payout CHECK (
            (PayoutAmount = 0 AND PaidOn IS NULL)
            OR (PayoutAmount > 0 AND PaidOn IS NOT NULL AND PaidOn >= OccurredOn))
    );
    CREATE INDEX IX_KROLIK_InsuranceCases_ContractId ON dbo.KROLIK_InsuranceCases(ContractId);
    CREATE INDEX IX_KROLIK_InsuranceCases_PaidOn ON dbo.KROLIK_InsuranceCases(PaidOn);
END;

IF OBJECT_ID(N'dbo.KROLIK_Users', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.KROLIK_Users (
        UserId INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_KROLIK_Users PRIMARY KEY,
        Login NVARCHAR(64) NOT NULL CONSTRAINT UQ_KROLIK_Users_Login UNIQUE,
        PasswordHash NVARCHAR(512) NOT NULL,
        Role NVARCHAR(20) NOT NULL,
        ClientId INT NULL CONSTRAINT FK_KROLIK_Users_Clients REFERENCES dbo.KROLIK_Clients(ClientId),
        IsActive BIT NOT NULL CONSTRAINT DF_KROLIK_Users_IsActive DEFAULT 1,
        CONSTRAINT CK_KROLIK_Users_Login CHECK (LEN(LTRIM(RTRIM(Login))) > 0),
        CONSTRAINT CK_KROLIK_Users_Role CHECK (
            (Role = N'Client' AND ClientId IS NOT NULL)
            OR (Role IN (N'Admin', N'Operator') AND ClientId IS NULL))
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.KROLIK_Users') AND name = N'UX_KROLIK_Users_ClientId')
    CREATE UNIQUE INDEX UX_KROLIK_Users_ClientId ON dbo.KROLIK_Users(ClientId) WHERE ClientId IS NOT NULL;
