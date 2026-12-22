# MASTERDATA.API — API Master Data de Clientes

Backend de la [SPEC-002](../MASTERDATA.Docs/specs/002-api-masterdata-clientes/spec.md).
Consulta datos de personas por documento resolviendo en cascada:
**BD propia → proveedores externos (en orden) → persiste el hit → responde.**

Fase 1 (esta entrega): **DNI**, carga inicial desde `dbo.Cliente`, autenticación por API key,
rate limiting por plan y metering. Los proveedores externos y el RUC llegan en fases siguientes.

## Arquitectura (Clean Architecture, .NET 8)

```
src/
  MasterData.Domain          Persona, Documento (codigos SUNAT + validacion DNI/RUC). Sin dependencias.
  MasterData.Application      Puertos (IPersonaRepository, IProveedorConsultaExterna, IConsultaLogRepository)
                             y el caso de uso ResolverPersonaService (la cascada).
  MasterData.Infrastructure  Dapper sobre el esquema masterdata; ApiKeyService (HMAC-SHA256 + pepper);
                             DocumentoHasher (SHA256 para el log); DI.
  MasterData.Api             Controllers, middleware de API key, rate limiting, Swagger.
  MasterData.Loader          Job de carga inicial dbo.Cliente (DNI) -> masterdata.Persona (idempotente).
tests/
  MasterData.Tests           xUnit: cascada (local/externo/fallback/caidos) y validacion de DNI.
db/
  001_schema_masterdata.sql  Esquema masterdata (idempotente): Persona, ApiKey, ConsultaLog.
```

La cascada: `ResolverPersonaService` busca local; si no hay, recorre los
`IProveedorConsultaExterna` registrados en orden (ante fallo/timeout pasa al siguiente);
un hit externo se persiste. **En Fase 1 no hay proveedores registrados**: todo miss local → 404.
Agregar un proveedor = implementar la interfaz y registrarlo en `DependencyInjection` (su propia feature).

## Endpoints

| Método | Ruta | Auth | Descripción |
|---|---|---|---|
| GET | `/api/v1/personas/dni/{numero}` | `X-Api-Key` | Consulta por DNI. `200`/`400`/`401`/`404`/`429`/`503`. |
| POST | `/api/v1/personas/dni/{numero}/verificar` | `X-Api-Key` | El consumidor confirma que el dato es correcto → `Verificado=1`. `200`/`400`/`401`/`404`. |
| PUT | `/api/v1/personas/dni/{numero}` | `X-Api-Key` | El consumidor **corrige** los datos → se persisten y quedan `Verificado=1`. `200`/`400`/`401`/`404`. |
| POST | `/api/v1/admin/apikeys` | `X-Admin-Token` | Crea una API key (devuelve el valor en claro una vez). |
| GET | `/api/v1/admin/consumo?apiKeyId=&desde=&hasta=` | `X-Admin-Token` | Consultas facturables por key y periodo. |
| GET | `/health` | — | Readiness: `200` si la BD responde, `503` si no (sin retry, falla rápido). |

> **¿Vas a consumir la API desde otro servicio?** Ver la **[Guía de integración](INTEGRACION.md)**
> (orientada a quien recibe una `X-Api-Key`).

## Cómo consumir la API

Toda llamada a `/api/v1/personas/*` requiere la cabecera `X-Api-Key`. La key la emite un
administrador (ver abajo) y se entrega **una sola vez** en claro; en BD solo vive su hash.

```bash
# Consultar una persona por DNI
curl -H "X-Api-Key: md_xxxxxxxxxxxxxxxxxxxxxxxx" \
     https://<host>/api/v1/personas/dni/40191817
```

Respuesta `200` (persona encontrada, local o vía proveedor externo):

```json
{
  "tipoDocumento": "01",
  "numeroDocumento": "00000001",
  "nombreCompleto": "JUAN PEREZ GOMEZ",
  "nombres": "JUAN",
  "apellidoPaterno": "PEREZ",
  "apellidoMaterno": "GOMEZ",
  "fechaNacimiento": null,
  "nacionalidad": null,
  "fuente": "local",
  "verificado": false,
  "fechaVerificacion": null
}
```

Los errores (`400`/`404`/`503`) devuelven `application/problem+json` (RFC 7807) con `title` y `detail`.

### Verificación del dato (flujo de dos pasos)

Cada registro trae `verificado` (arranca en `false`). El consumidor confirma su exactitud con un
segundo endpoint; al confirmarlo pasa a `true` y queda registrado **qué key** lo verificó y **cuándo**.
`verificado = true` significa *"un consumidor lo confirmó"*, **no** *"confirmado contra RENIEC/SUNAT"*.

```bash
# 1) consultar  ->  2) si el dato es correcto, confirmarlo
curl -X POST -H "X-Api-Key: md_xxxx" \
     https://<host>/api/v1/personas/dni/44556677/verificar
# -> { "numeroDocumento": "44556677", "verificado": true }
```

Si el dato está **mal**, el consumidor lo corrige con `PUT`: se persiste la corrección y queda
`verificado: true` (con `Fuente = correccion-consumidor` y la key que lo hizo). Devuelve `404` si
el DNI no existe (por esta vía no se crean registros nuevos). `nombres` es obligatorio; `fechaNacimiento`
en formato `yyyy-MM-dd`.

```bash
curl -X PUT -H "X-Api-Key: md_xxxx" -H "Content-Type: application/json" \
  -d '{"nombres":"Ana","apellidoPaterno":"Peralta","apellidoMaterno":"Anticona","fechaNacimiento":"1990-05-12"}' \
  https://<host>/api/v1/personas/dni/44556677
# -> la persona corregida, con "verificado": true
```

Códigos de estado:

| Código | Significado | Qué hacer |
|---|---|---|
| `200` | Encontrada. | Usar el cuerpo. |
| `400` | DNI inválido (no son 8 dígitos). | Corregir el número. |
| `401` | Falta `X-Api-Key` o es inválida/inactiva. | Revisar la key. |
| `404` | No existe en BD ni en proveedores. | No reintentar; no está. |
| `429` | Se superó el límite diario del plan. | Esperar a la siguiente ventana. |
| `503` | Todos los proveedores externos cayeron. | Reintentar más tarde (backoff). |

Emitir una API key (solo administración, requiere `X-Admin-Token`):

```bash
curl -X POST https://<host>/api/v1/admin/apikeys \
  -H "X-Admin-Token: <token-admin>" -H "Content-Type: application/json" \
  -d '{"clienteNombre":"Cliente Demo","plan":"basico","limiteDiario":1000}'
# -> { "apiKey": "md_xxxxxxxxxxxxxxxxxxxxxxxx" }   (guárdala: no se vuelve a mostrar)
```

## Seguridad

- **Autenticación por API key.** La key (`md_<secreto>`) se guarda hasheada con **HMAC-SHA256 + pepper**;
  el lookup es por prefijo de 12 chars y la comparación es de **tiempo constante** (`FixedTimeEquals`),
  sin timing leaks. El pepper nunca está en el repo (Key Vault / User Secrets / env var).
- **Rate limiting por key y plan** (ventana fija diaria) → `429` al excederse. En memoria por instancia;
  multi-instancia requiere store distribuido (Redis) — deuda registrada.
- **Sin PII en logs.** `ConsultaLog` guarda solo el **SHA256** del documento, nunca el número en claro.
- **HTTPS forzado** (`UseHttpsRedirection`) y **Swagger solo en Development**.
- **Secretos fuera del repo (R9).** Nada de connection strings, pepper, tokens ni keys versionados;
  `.gitignore` excluye `.env`, `secrets.json` y `appsettings.*.local.json`.
- **Endpoints `/admin` protegidos** con `X-Admin-Token` (comparación de tiempo constante).
- **Pendiente antes de exponer comercialmente:** base legal (Ley 29733), consentimiento y ARCO — ver
  *Deuda registrada*.

## Despliegue (CI/CD)

`.github/workflows/ci.yml`: en `push`/`pull_request` compila y corre los tests; solo en `push`
publica y despliega a Azure App Service, y verifica `/health`. Un solo job, **sin artifact**
(no consume cuota de almacenamiento).

- **Rama → entorno:** `main` → `env.prd`, cualquier otra → `env.dev`.
- **Variables de entorno de GitHub** (por entorno): `NAME_APPSERVICES`, `HEALTH_CHECK_URL`.
- **Secretos de GitHub** (por entorno): `PUBLISHPROFILE_APPLICATION` (publish profile del App Service).
- **App Settings del App Service** (se inyectan como variables de entorno): `ConnectionStrings__MasterData`,
  `Security__ApiKeyPepper`, `Security__AdminToken`. **Aquí van los secretos de producción**, nunca en el repo.

## Configuración (secretos fuera del repo — R9)

Se leen de variables de entorno / User Secrets / Key Vault. Ver [`.env.example`](.env.example).

- `ConnectionStrings__MasterData` — BD destino (`sqlTorreCentral`).
- `Security__ApiKeyPepper` — pepper del HMAC de las API keys.
- `Security__AdminToken` — token de los endpoints `/admin`.
- `Decolecta__Token` — bearer de Decolecta para la consulta de RUC (opcional: sin él la API arranca y el RUC responde desde la base propia o `503`).
- `Decolecta__TopeMensual` — tope propio de consultas a Decolecta por mes calendario UTC (por defecto 90; el plan gratuito da 100).
- Loader: `MD_SOURCE_CONN` (origen), `MD_DEST_CONN` (destino).

## Puesta en marcha

```bash
# 1. Crear el esquema en destino (idempotente)
sqlcmd -S <host> -U <user> -d sqlTorreCentral -C -N -i db/001_schema_masterdata.sql

# 2. Carga inicial (DNI de dbo.Cliente -> masterdata.Persona)
export MD_SOURCE_CONN='...'; export MD_DEST_CONN='...'
dotnet run --project src/MasterData.Loader -c Release

# 3. API
export ConnectionStrings__MasterData='...'; export Security__ApiKeyPepper='...'; export Security__AdminToken='...'
dotnet run --project src/MasterData.Api -c Release

# 4. Pruebas
dotnet test
```

## Deuda registrada

- **Legal (Ley 29733):** diferida por decisión del desarrollador (ver gate en la SPEC-002).
  Antes de exponer comercialmente: base legal/consentimiento, ANPD, filtro `ConsentimientoDatos`, ARCO.
- **Rate limiting en memoria:** ventana fija por instancia. Multi-instancia requiere store distribuido (Redis).
- **Swagger:** solo habilitado en Development.
