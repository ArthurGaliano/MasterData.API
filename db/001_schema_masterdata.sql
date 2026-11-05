-- SPEC-002 — Esquema masterdata en sqlTorreCentral (idempotente).
-- No toca objetos de dbo. Re-ejecutable sin error.

IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = 'masterdata')
    EXEC('CREATE SCHEMA masterdata');
GO

-- Personas (master data de la BD propia) -----------------------------------
IF OBJECT_ID('masterdata.Persona') IS NULL
BEGIN
    CREATE TABLE masterdata.Persona (
        Id                   INT IDENTITY(1,1) CONSTRAINT PK_Persona PRIMARY KEY,
        TipoDocumento        CHAR(2)        NOT NULL,          -- codigo SUNAT: 01=DNI,06=RUC,04=CE,07=PAS
        NumeroDocumento      VARCHAR(20)    NOT NULL,
        Nombres              NVARCHAR(150)  NOT NULL,
        ApellidoPaterno      NVARCHAR(100)  NULL,
        ApellidoMaterno      NVARCHAR(100)  NULL,
        FechaNacimiento      DATE           NULL,
        Nacionalidad         VARCHAR(10)    NULL,
        Email                NVARCHAR(256)  NULL,
        Fuente               VARCHAR(40)    NOT NULL,          -- carga-inicial | <proveedor>
        FechaConsultaFuente  DATETIME2(0)   NULL,
        FechaCreacion        DATETIME2(0)   NOT NULL CONSTRAINT DF_Persona_FechaCreacion DEFAULT SYSUTCDATETIME(),
        FechaActualizacion   DATETIME2(0)   NOT NULL CONSTRAINT DF_Persona_FechaActualizacion DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_Persona_Documento UNIQUE (TipoDocumento, NumeroDocumento)
    );
END
GO

-- API keys (autenticacion y plan; la key viva se guarda hasheada) -----------
IF OBJECT_ID('masterdata.ApiKey') IS NULL
BEGIN
    CREATE TABLE masterdata.ApiKey (
        Id             INT IDENTITY(1,1) CONSTRAINT PK_ApiKey PRIMARY KEY,
        ClienteNombre  NVARCHAR(150) NOT NULL,
        KeyPrefix      VARCHAR(12)   NOT NULL,                 -- prefijo publico para lookup
        HashApiKey     VARCHAR(128)  NOT NULL,                 -- HMAC-SHA256(key) base64
        [Plan]         VARCHAR(40)   NOT NULL CONSTRAINT DF_ApiKey_Plan DEFAULT 'free',
        LimiteDiario   INT           NOT NULL CONSTRAINT DF_ApiKey_Limite DEFAULT 1000,
        Activo         BIT           NOT NULL CONSTRAINT DF_ApiKey_Activo DEFAULT 1,
        FechaCreacion  DATETIME2(0)  NOT NULL CONSTRAINT DF_ApiKey_FechaCreacion DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_ApiKey_Prefix UNIQUE (KeyPrefix)
    );
END
GO

-- Log de consultas (auditoria + metering para facturacion) ------------------
-- El documento se guarda hasheado, nunca en claro (seguridad M-3).
IF OBJECT_ID('masterdata.ConsultaLog') IS NULL
BEGIN
    CREATE TABLE masterdata.ConsultaLog (
        Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_ConsultaLog PRIMARY KEY,
        ApiKeyId       INT           NULL,
        DocumentoHash  VARCHAR(64)   NOT NULL,                 -- SHA256 hex del tipo+numero
        TipoDocumento  CHAR(2)       NULL,
        Resultado      VARCHAR(20)   NOT NULL,                 -- local|externo|no-encontrado|invalido|proveedores-caidos
        Proveedor      VARCHAR(40)   NULL,
        LatenciaMs     INT           NULL,
        Fecha          DATETIME2(0)  NOT NULL CONSTRAINT DF_ConsultaLog_Fecha DEFAULT SYSUTCDATETIME()
    );
    -- Agregacion de consumo facturable por cliente y periodo (criterio 11).
    CREATE INDEX IX_ConsultaLog_ApiKey_Fecha ON masterdata.ConsultaLog (ApiKeyId, Fecha) INCLUDE (Resultado);
END
GO
