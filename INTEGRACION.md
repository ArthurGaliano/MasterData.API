# Guía de integración — Master Data API

Documento para un servicio o equipo que **consume** la API. Consulta datos de personas por
documento (DNI) y de empresas por RUC. Asume que ya recibiste tu **API key** (`X-Api-Key`).

- **Base URL:** `https://prdapimasterdata-dybgcbgffxesdgeg.australiacentral-01.azurewebsites.net`
- **Formato:** JSON (`application/json`). Errores en `application/problem+json` (RFC 7807).
- **Versión:** todos los paths cuelgan de `/api/v1`.

## Autenticación

Toda llamada lleva la cabecera **`X-Api-Key`** con la key que te compartieron:

```
X-Api-Key: md_xxxxxxxxxxxxxxxxxxxxxxxx
```

- La key es **secreta**: guardála en una variable de entorno / secret manager de tu servicio,
  **nunca** en el código fuente, en el repositorio ni en un cliente de navegador/móvil.
- Si se filtra o la perdés, pedí que la **revoquen y emitan una nueva** (no se puede recuperar).
- Sin key válida → `401`.

## Endpoints

| Método | Ruta | Descripción |
|---|---|---|
| `GET` | `/api/v1/personas/dni/{numero}` | Consulta una persona por DNI. |
| `POST` | `/api/v1/personas/dni/{numero}/verificar` | Confirma que el dato mostrado es correcto. |
| `PUT` | `/api/v1/personas/dni/{numero}` | Corrige los datos de la persona. |
| `GET` | `/api/v1/empresas/ruc/{numero}` | Consulta una empresa por RUC. |

`{numero}` = DNI de **8 dígitos** en las rutas de personas, RUC de **11 dígitos** en la de empresas.

### 1) Consultar por DNI

```bash
curl -H "X-Api-Key: md_xxxx" \
  "$BASE/api/v1/personas/dni/44556677"
```

Respuesta `200`:

```json
{
  "tipoDocumento": "DNI",
  "numeroDocumento": "44556677",
  "nombres": "Ana",
  "apellidoPaterno": "Peralta",
  "apellidoMaterno": "Anticona",
  "nombreCompleto": "Ana Peralta Anticona",
  "fechaNacimiento": "1990-05-12",
  "nacionalidad": null,
  "fuente": "local",
  "verificado": true,
  "fechaVerificacion": "2026-11-05T06:53:37Z"
}
```

### 2) Confirmar que el dato es correcto

Si lo que devuelve la consulta ya es correcto, lo confirmás (queda `verificado: true`). Sin body:

```bash
curl -X POST -H "X-Api-Key: md_xxxx" \
  "$BASE/api/v1/personas/dni/44556677/verificar"
# -> { "numeroDocumento": "44556677", "verificado": true }
```

### 3) Corregir un dato

Si el dato está **mal**, mandás los valores corregidos. Se persisten y queda `verificado: true`.

```bash
curl -X PUT -H "X-Api-Key: md_xxxx" -H "Content-Type: application/json" \
  -d '{"nombres":"Ana","apellidoPaterno":"Peralta","apellidoMaterno":"Anticona","fechaNacimiento":"1990-05-12"}' \
  "$BASE/api/v1/personas/dni/44556677"
```

Body:

| Campo | Requerido | Formato |
|---|---|---|
| `nombres` | sí | texto |
| `apellidoPaterno` | no | texto |
| `apellidoMaterno` | no | texto |
| `fechaNacimiento` | no | `yyyy-MM-dd` |
| `nacionalidad` | no | texto corto |
| `email` | no | texto |

Devuelve la persona corregida (mismo shape que el `GET`). `404` si el DNI no existe (por esta vía
no se crean registros nuevos).

### 4) Consultar una empresa por RUC

```bash
curl -H "X-Api-Key: md_xxxx" \
  "$BASE/api/v1/empresas/ruc/20131312955"
```

Respuesta `200`:

```json
{
  "ruc": "20131312955",
  "razonSocial": "SUPERINTENDENCIA NACIONAL DE ADUANAS Y DE ADMINISTRACION TRIBUTARIA - SUNAT",
  "estado": "ACTIVO",
  "condicion": "HABIDO",
  "direccion": "AV. GARCILASO DE LA VEGA NRO 1472",
  "fuente": "externo",
  "fechaConsulta": "2026-12-21T15:04:05Z",
  "desactualizado": false
}
```

El RUC se valida con su dígito verificador (módulo 11): un RUC mal formado responde `400` sin consultar
a nadie. Acepta RUC que empiezan con `20` (empresas) y con `10` (personas naturales: la razón social es
un nombre y la dirección un domicilio; trátalos como dato personal).

| Campo | Tipo | Nota |
|---|---|---|
| `ruc` | string | El RUC consultado. |
| `razonSocial` | string | Razón social (o nombre, si el RUC empieza con `10`). |
| `estado` | string | Estado del contribuyente en SUNAT (p. ej. `ACTIVO`). |
| `condicion` | string | Condición de domicilio (p. ej. `HABIDO`). |
| `direccion` | string? | Domicilio fiscal, o `null`. |
| `fuente` | string | `local` (base propia) o `externo` (se consultó a SUNAT y se guardó en esta respuesta). |
| `fechaConsulta` | string | ISO-8601 UTC de cuándo se trajo el dato de SUNAT. |
| `desactualizado` | bool | `true` = el dato guardado tiene **más de 30 días** y no se pudo refrescar ahora; muéstralo con cautela y vuelve a consultar más tarde. |

Un dato guardado se reutiliza hasta 30 días; pasado ese plazo se vuelve a consultar. Si en ese momento el
proveedor externo no está disponible, se responde el dato vencido con `desactualizado: true`; si no hay
ningún dato guardado, `503`.

**Cupo.** Los RUC que no están guardados salen a un proveedor externo de plan gratuito: **90 consultas al mes**
(mes calendario UTC) repartidas entre todos los consumidores. Al agotarse, los RUC nuevos responden `503` hasta
el mes siguiente; los ya guardados siguen respondiendo. Los RUC que SUNAT no tiene (`404`) **no se guardan**
y cada consulta repetida gasta cupo: recuerda del lado tuyo los `404` (p. ej. 24 horas) en vez de reintentar.
La ruta comparte con la de DNI el límite diario de tu key.

## Campos de la respuesta (DNI)

| Campo | Tipo | Nota |
|---|---|---|
| `tipoDocumento` | string | `DNI` por ahora. |
| `numeroDocumento` | string | El documento consultado. |
| `nombres` | string | Nombres de pila. |
| `apellidoPaterno` / `apellidoMaterno` | string? | Pueden venir `null`. |
| `nombreCompleto` | string | Nombre armado, sin duplicados. **Campo recomendado para mostrar.** |
| `fechaNacimiento` | string? | `yyyy-MM-dd` o `null`. |
| `nacionalidad` | string? | Puede venir `null`. |
| `fuente` | string | Dónde se resolvió la consulta (`local`). |
| `verificado` | bool | `true` = **un consumidor lo confirmó/corrigió**, *no* "confirmado contra RENIEC". |
| `fechaVerificacion` | string? | ISO-8601 UTC, o `null` si nunca se verificó. |

## Códigos de estado

| Código | Significado | Qué hacer |
|---|---|---|
| `200` | OK. | Usar el cuerpo. |
| `400` | DNI inválido (≠ 8 dígitos), RUC inválido (≠ 11 dígitos o dígito verificador incorrecto) o body inválido. | Corregir la entrada. |
| `401` | Falta `X-Api-Key` o es inválida/inactiva. | Revisar la key. |
| `404` | El DNI no existe en la base, o el RUC no existe en SUNAT. | No reintentar; no está. |
| `429` | Superaste el límite diario de tu plan. | Esperar a la siguiente ventana (ver abajo). |
| `503` | Dependencia no disponible (en RUC: proveedor externo caído, sin cupo del mes o sin credencial, y sin dato guardado). | Reintentar más tarde con backoff. |

Los errores traen cuerpo `problem+json`:

```json
{ "title": "DNI invalido", "status": 400, "detail": "El DNI debe tener 8 digitos numericos." }
```

## Límite de uso (rate limiting)

Tu key tiene un **límite diario** según su plan (ventana fija de 24 h). Al superarlo recibís `429`
hasta que la ventana se reinicie. Diseñá tu integración para:

- Cachear del lado tuyo los resultados que ya consultaste cuando aplique.
- Ante `429`/`503`, reintentar con **backoff exponencial** (p. ej. 1s, 2s, 4s…), no en bucle cerrado.

## Buenas prácticas de seguridad

- Tratá la `X-Api-Key` como una credencial: fuera del código, fuera del repo, fuera del front-end.
- Llamá siempre por **HTTPS** (la API redirige a HTTPS).
- No registres en tus logs el documento consultado ni los datos personales devueltos.
- Si tu servicio es público, hacé las llamadas **desde el backend**, nunca exponiendo la key al cliente.
