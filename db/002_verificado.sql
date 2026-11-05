-- 002: verificacion por el consumidor.
-- El dato se marca Verificado=1 cuando un consumidor (con API key) confirma que es correcto.
-- Los registros cargados masivamente arrancan en 0. Idempotente.

IF COL_LENGTH('masterdata.Persona', 'Verificado') IS NULL
    ALTER TABLE masterdata.Persona ADD Verificado BIT NOT NULL CONSTRAINT DF_Persona_Verificado DEFAULT 0;
GO
IF COL_LENGTH('masterdata.Persona', 'FechaVerificacion') IS NULL
    ALTER TABLE masterdata.Persona ADD FechaVerificacion DATETIME2(0) NULL;
GO
-- Quien confirmo (auditoria/traza): 'verificado' significa "un consumidor lo confirmo", no una fuente oficial.
IF COL_LENGTH('masterdata.Persona', 'VerificadoPorApiKeyId') IS NULL
    ALTER TABLE masterdata.Persona ADD VerificadoPorApiKeyId INT NULL;
GO
