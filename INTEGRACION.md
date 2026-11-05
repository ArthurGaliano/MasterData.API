# Guía de integración — Master Data API

Documento para un servicio o equipo que **consume** la API. Consulta datos de personas por
documento (DNI). Asume que ya recibiste tu **API key** (`X-Api-Key`).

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

`{numero}` = DNI de **8 dígitos**.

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

## Campos de la respuesta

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
| `400` | DNI inválido (≠ 8 dígitos) o body inválido. | Corregir la entrada. |
| `401` | Falta `X-Api-Key` o es inválida/inactiva. | Revisar la key. |
| `404` | El DNI no existe en la base. | No reintentar; no está. |
| `429` | Superaste el límite diario de tu plan. | Esperar a la siguiente ventana (ver abajo). |
| `503` | Dependencia no disponible. | Reintentar más tarde con backoff. |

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
