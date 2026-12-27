# Jellywatch API

[English](README.md) · [Español](README.es.md) · [Cliente web](https://github.com/David-H-Afonso/Jellywatch.Front) · [Actions](https://github.com/David-H-Afonso/Jellywatch.Api/actions) · [Versiones](https://github.com/David-H-Afonso/Jellywatch.Api/releases)

Jellywatch registra la actividad de reproducción de Jellyfin por usuario y perfil.
Incluye historial, estrenos, estadísticas, importación de datos y metadatos de
TMDB, TVMaze y OMDb. Usa ASP.NET Core, EF Core y SQLite.

## Ejecutar en local

Instala el [SDK de .NET 9](https://dotnet.microsoft.com/download/dotnet/9.0).

```sh
git clone https://github.com/David-H-Afonso/Jellywatch.Api.git
cd Jellywatch.Api
cp .env.example .env
dotnet restore Jellywatch.Api.sln
```

En PowerShell, usa `Copy-Item .env.example .env`. Define en ese archivo local
`JWT_SECRET_KEY` (clave de firma aleatoria y única) y `DATABASE_PATH` (ruta de
SQLite con permiso de escritura). Configura las claves de Jellyfin y de metadatos
que vayas a utilizar. El arranque lee `.env` y aplica las migraciones de SQLite.

```sh
dotnet run --project Jellywatch.Api.csproj --launch-profile http
```

El perfil HTTP escucha en **http://localhost:5011**. `/swagger` documenta la API
y `/health` separa el estado de SQLite y Jellyfin; devuelve 503 si alguno falla.

## Configuración e integración

- `JELLYFIN_BASE_URL`, `JELLYFIN_API_KEY` y `JELLYFIN_WEBHOOK_SECRET` configuran la
  conexión y los webhooks de Jellyfin (el secreto llega en la cabecera `X-Webhook-Secret`).
  `JELLYFIN_ALLOWED_URLS`, opcional y separada por comas, limita con qué direcciones de
  Jellyfin se puede entrar. Vacía, admite cualquiera, pero una distinta de
  `JELLYFIN_BASE_URL` solo puede crear cuentas nuevas sin permisos de administrador. `CORS_ALLOWED_ORIGINS` admite orígenes
  separados por comas.
- `.env.example` enumera las opciones de metadatos y Web Push. Las claves de
  TMDB/OMDb y la privada de VAPID se guardan en la API. Web Push también requiere
  permiso individual del navegador. La actualización diaria de metadatos tiene
  sus propios ajustes de hora, zona y pausa entre títulos.
- La [integración con Household](docs/household-integration.md) documenta el
  retorno exacto, la autorización persistente, sus permisos y la revocación.

## Compilar, probar y publicar

```sh
dotnet build Jellywatch.Api.sln --configuration Release
dotnet test Jellywatch.Api.sln --configuration Release --no-build
node scripts/versioning/cli.mjs install
```

Node.js 22+ solo es necesario para los [hooks de versionado por commit](scripts/versioning/README.md).
Las pruebas en `tests/Jellywatch.Api.Tests` usan datos desechables. Actions valida
el rango de commits y publica el HEAD verificado de `main` como
`ghcr.io/david-h-afonso/jellywatch-api:<versión>` y una release de GitHub. Los
pushes a `ci/*` construyen la imagen sin publicarla.

El contenedor escucha en el puerto **8080**. Monta `/app/data` y deja `DATABASE_PATH`
dentro de ese volumen. Haz una copia de SQLite y las imágenes antes de actualizar.
Si la API no arranca, comprueba la clave de firma y los permisos del volumen. Si
falla Jellyfin, revisa su URL y la clave desde el servidor de Jellywatch. Comunica
errores en [GitHub Issues](https://github.com/David-H-Afonso/Jellywatch.Api/issues).

## Licencia

Software propietario; todos los derechos reservados.
