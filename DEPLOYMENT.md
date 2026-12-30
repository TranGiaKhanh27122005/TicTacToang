# Deployment Guide

## Transferring an existing SQLite database to PostgreSQL

`tools/DatabaseTransfer` copies the mapped application tables from SQLite to a **new, empty** PostgreSQL database. The source is opened read-only. The target schema is created first, then rows are inserted in one transaction and checked by table count before commit. Existing target tables cause the tool to stop; it will not overwrite an existing deployment. If a failure occurs, verify the target state before retrying: an empty schema may remain, and a connection failure during commit can leave an uncertain outcome.

Stop application writers and take a backup of the SQLite database before migration. Keep the backup private because it contains accounts and transaction data. Never commit the backup, passwords, or connection string. Configure the target connection with the environment variable below using a securely supplied connection string; do not use the example local password for a hosted database.

```powershell
$env:TICTACTOANG_TRANSFER_POSTGRES = '<PostgreSQL connection string>'
dotnet run --project tools/DatabaseTransfer/DatabaseTransfer.csproj -- Data/tictactoang.db
Remove-Item Env:TICTACTOANG_TRANSFER_POSTGRES
```

The tool prints table names and row counts, not account details. It transfers the mapped tables including optional analytics cache/audit/activity tables when present. Internal SQLite metadata and unmapped tables are not copied. Counts alone do not prove all workflows work: validate representative accounts, match history, revenue, tenant isolation, and login against the destination before any public deployment.

The initial local test used PostgreSQL in a Docker container bound to `127.0.0.1:55432`; it is not an AWS database and remains running until its owner stops it. A public deployment still needs secure network access, TLS, credentials management, backups, and appropriately restricted database permissions.

This project can be deployed as a Docker web service. Docker is the recommended path because the app uses Blazor Server and needs predictable runtime settings.

## Recommended Host

The simplest GitHub-connected option is Render using the included `render.yaml` blueprint.

Render web services provide a `PORT` environment variable. The Dockerfile binds ASP.NET Core to `${PORT}` automatically, falling back to port `8080` for local Docker runs.

## Files Used For Deployment

| File | Purpose |
| --- | --- |
| `Dockerfile` | Builds and runs the Blazor web app |
| `.dockerignore` | Keeps build output, local database files, logs, and local notes out of the image |
| `render.yaml` | Render blueprint for a Docker web service and PostgreSQL database |
| `USER_GUIDE.md` | User/admin operating instructions |

## Local Docker Test

Start Docker Desktop first. The Docker CLI must be able to connect to the Linux engine.

From the project root:

```powershell
docker build -t tictactoang .
docker run --rm -p 8080:8080 -v ${PWD}\Data:/app/Data tictactoang
```

Open:

```text
http://localhost:8080
```

Stop the container with `Ctrl + C`.

## Deploy To Render

1. Push the repository to GitHub.
2. Open Render.
3. Choose `New` -> `Blueprint`.
4. Select the GitHub repository.
5. Render will detect `render.yaml`.
6. Create the service.
7. Wait for the Docker build and deployment to finish.
8. Open the generated Render URL.

The included `render.yaml` provisions a Render PostgreSQL database named:

```text
tictactoang-db
```

The service receives its PostgreSQL connection string through:

```text
ConnectionStrings__DefaultConnection
```

The deployed service also sets:

```text
Database__Provider=Postgres
```

## Environment Variables

These values are set in the Dockerfile for local container testing:

```text
ASPNETCORE_ENVIRONMENT=Production
Database__Provider=Sqlite
ConnectionStrings__DefaultConnection=Data Source=/app/Data/tictactoang.db
```

For Render cloud deployment, `render.yaml` overrides the database provider to `Postgres`, injects the PostgreSQL connection string, and generates a JWT signing key.

The current Render blueprint deploys the Blazor web app directly, so the separate REST API does not require a browser CORS origin there. If you deploy the API separately, set `Cors__AllowedOrigins__0` to the exact HTTPS address of the frontend. The API refuses to start outside Development if `Jwt__Key` or an allowed CORS origin is missing.

For another host using PostgreSQL, set:

```text
Database__Provider=Postgres
ConnectionStrings__DefaultConnection=<your PostgreSQL connection string>
Jwt__Key=<a long random secret>
Jwt__Issuer=TicTacToang
Jwt__Audience=TicTacToang.Client
Cors__AllowedOrigins__0=https://your-frontend.example
```

## Deploy To Another Docker Host

Build and run:

```powershell
docker build -t tictactoang .
docker run -d --name tictactoang -p 80:8080 -v tictactoang-data:/app/Data tictactoang
```

Then open the server IP or domain.

## Test Accounts

| Type | Username | Password |
| --- | --- | --- |
| Admin | `admin` | `Admin@1234` |
| Premium player | `playera` | `PlayerA@123` |
| Normal player | `playerb` | `PlayerB@123` |

Additional demo accounts use:

```text
Demo@1234
```

## Notes

- Do not commit `Data/tictactoang.db`; it is local runtime data.
- Demo data is seeded automatically when the database is empty.
- Render deployment uses PostgreSQL to satisfy production-style database requirements.
- The admin console includes suspicious match detection and AI analytics for a more distinctive management workflow.
