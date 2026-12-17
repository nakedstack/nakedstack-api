# nakedstack-api

Backend di nakedstack (ASP.NET Core, C#): API REST, database PostgreSQL con pgvector, AI, layout delle mappe concettuali e interpretazione del markdown.

## Stack

- .NET 10 / ASP.NET Core Minimal API
- PostgreSQL 16 con estensione pgvector (accesso tramite Npgsql)
- Provider LLM compatibile OpenAI (default OpenRouter)
- Libreria tipi condivisi `nakedstack-contracts` (ProjectReference)

## Struttura

- `NakedStack.Api/Ai/` — client LLM, embeddings e JEV, prompt, parser delle risposte, decisore AI per pagina.
- `NakedStack.Api/ConceptMap/` — builder delle viste mappe concettuali e layout.
- `NakedStack.Api/Configuration/` — caricamento del file `.env`.
- `NakedStack.Api/Data/` — repository PostgreSQL, inizializzazione schema e accesso al database.
- `NakedStack.Api/Endpoints/` — endpoint REST per pagine, blocchi, AI, mappe concettuali e RAG.
- `NakedStack.Api/Rag/` — servizio RAG e memoria vettoriale.
- `NakedStack.Api/Rendering/` — renderer markdown.

## Configurazione

La configurazione di default sta in `NakedStack.Api/appsettings.json`:

| Variabile             | Descrizione                                            | Default                                                        |
| --------------------- | ------------------------------------------------------ | -------------------------------------------------------------- |
| `DATABASE_URL`        | URL di connessione PostgreSQL                          | `postgresql://nakedstack:nakedstack@localhost:5434/nakedstack` |
| `LLM_API_KEY`         | Chiave API del provider LLM                            | vuota in `appsettings.json` (obbligatoria a runtime)           |
| `LLM_BASE_URL`        | Base URL del provider                                  | `https://openrouter.ai/api/v1`                                 |
| `LLM_MODEL_CHAT`      | Modello per chat, ricerca, mappe, titoli e descrizioni | `deepseek/deepseek-chat`                                       |
| `LLM_MODEL_DECISION`  | Modello decisionale JEV                                | `typesafe/jev-1.16`                                            |
| `LLM_MODEL_EMBEDDING` | Modello di embedding (1024 dimensioni)                 | `cohere/embed-multilingual-v3.0`                               |
| `CORS_ORIGINS`        | Origini consentite, separate da virgola                | `http://localhost:3000`                                        |

Il profilo di avvio locale in `NakedStack.Api/Properties/launchSettings.json` imposta `applicationUrl`, `ASPNETCORE_ENVIRONMENT` e `LLM_API_KEY`. Non committare la chiave API.

Come fallback viene caricato anche un file `.env` nella cartella `nakedstack-api` o `docker/.env` nella radice del workspace.

## Avvio

```powershell
dotnet run --project NakedStack.Api
```

Il servizio ascolta su `http://localhost:5080`. Health check: `GET /health`.

## Endpoint principali

- `/api/pages` — albero pagine, preferiti, cestino, antenati.
- `/api/blocks` — creazione, modifica, riordino e cancellazione blocchi.
- `/api/pages/{id}/ai`, `/api/pages/{id}/ai/apply`, `/api/pages/{id}/ai/inline` — AI di pagina e inline.
- `/api/chat`, `/api/pages/{id}/chat`, `/api/node-chat` — chat con contesto RAG.
- `/api/concept-map`, `/api/node-description` — mappe concettuali e descrizioni dei nodi.
- `/api/rag/search`, `/api/rag/stats`, `/api/rag/reindex` — memoria vettoriale.
