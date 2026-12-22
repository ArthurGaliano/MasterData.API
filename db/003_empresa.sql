-- SPEC-003 — Empresas por RUC en el esquema masterdata (idempotente).
-- No toca dbo ni las tablas existentes de masterdata. Re-ejecutable sin error.

IF OBJECT_ID('masterdata.Empresa') IS NULL
BEGIN
    CREATE TABLE masterdata.Empresa (
        Ruc                  CHAR(11)       NOT NULL CONSTRAINT PK_Empresa PRIMARY KEY,
        RazonSocial          NVARCHAR(300)  NOT NULL,
        Estado               VARCHAR(40)    NOT NULL,
        Condicion            VARCHAR(40)    NOT NULL,
        Direccion            NVARCHAR(400)  NULL,
        Fuente               VARCHAR(40)    NOT NULL,          -- <proveedor>
        FechaConsultaFuente  DATETIME2(0)   NOT NULL,
        FechaCreacion        DATETIME2(0)   NOT NULL CONSTRAINT DF_Empresa_FechaCreacion DEFAULT SYSUTCDATETIME(),
        FechaActualizacion   DATETIME2(0)   NOT NULL CONSTRAINT DF_Empresa_FechaActualizacion DEFAULT SYSUTCDATETIME()
    );
END
GO
