# nakedstack-api

Backend di nakedstack (ASP.NET Core, C#): API REST, database PostgreSQL con pgvector, AI, layout delle mappe concettuali e interpretazione del markdown.

## Stack

- .NET 10 / ASP.NET Core Minimal API
- PostgreSQL 16 con estensione pgvector (accesso tramite Npgsql)
- Provider LLM compatibile OpenAI (default OpenRouter)
- Libreria tipi condivisi `nakedstack-contracts` (ProjectReference)

## Struttura

- `NakedStack.Api/Agents/` — agenti della biblioteca (Bibliotecario, Chiarimenti, Tutor, Scrittore, Archivista, Ricercatore, Ripresa, Cartografo, Memoria, Moderatore), catalogo e router JEV.
- `NakedStack.Api/Skills/` — skill riutilizzabili dagli agenti: ricerca, creazione pagina/cartella/grafico, aggiornamento pagina/grafico.
- `NakedStack.Api/Ai/` — client LLM, embeddings e JEV, prompt, parser delle risposte, decisore AI per pagina.
- `NakedStack.Api/ConceptMap/` — generatore, builder delle viste mappe concettuali e layout.
- `NakedStack.Api/Configuration/` — caricamento del file `.env`.
- `NakedStack.Api/Data/` — repository PostgreSQL, inizializzazione schema e accesso al database.
- `NakedStack.Api/Endpoints/` — endpoint REST per pagine, blocchi, agenti, AI, mappe concettuali e RAG.
- `NakedStack.Api/Rag/` — servizio RAG e memoria vettoriale.
- `NakedStack.Api/Rendering/` — renderer markdown.

## Agenti e biblioteca

La piattaforma e organizzata come una biblioteca: ogni pagina o cartella puo contenere pagine, cartelle e grafici, e ogni agente ha le proprie skill per operare sui contenuti.

- `MessageIntentDecider` classifica con JEV ogni messaggio: saluto, richiesta, domanda, risposta, insulto o altro.
- `AgentRouter` (il Bibliotecario che smista) sceglie l'agente con JEV in base all'intento, allo storico e al contesto di vista.
- `MemoryAgent` archivia le informazioni fornite dall'utente senza rispondere; `GuardianAgent` gestisce gli insulti con calma.
- `ResearcherAgent` controlla se l'argomento e gia in una pagina (la segnala) oppure crea una nuova pagina con il contenuto della risposta.
- `ResumeAgent` riprende un contenuto dalla memoria: ritrova la pagina esistente o la crea dal contenuto gia presente, senza generare contenuto nuovo.
- `DetailLevelDecider` usa JEV per decidere il livello di dettaglio (base, intermedio, avanzato) della richiesta.
- `ClarificationAgent` e `ClarificationSkill` usano JEV e il modello per fare domande all'utente con opzioni di risposta quando la richiesta e ambigua o incompleta.
- Senza una pagina aperta, se l'utente non indica un argomento concreto, risponde il `LibrarianAgent` chiedendo di cosa vuole parlare con opzioni.
- Le skill sono classi `ILibrarySkill` iniettate negli agenti; per aggiungere un agente basta implementare `IAgent` e registrarlo in `Program.cs`.
- `WorkTrace` raccoglie le fasi di lavoro (JEV, agente, skill) e le espone in `AskResponse.Activity` e in streaming su `/api/ai/ask/stream`.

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
- `/api/agents` — catalogo degli agenti e delle loro skill.
- `/api/ai/ask` — richiesta unificata all'assistente: il router JEV sceglie l'agente in base al contesto. Con `memoryId` riprende un contenuto della memoria vettoriale come contesto.
- `/api/ai/ask/stream` — come `/api/ai/ask` ma invia in streaming gli eventi `step` (JEV, agenti, skill) e l'evento finale `result`.
- `/api/pages/{id}/ai`, `/api/pages/{id}/ai/apply`, `/api/pages/{id}/ai/inline` — AI di pagina e inline.
- `/api/chat`, `/api/pages/{id}/chat`, `/api/node-chat` — chat con contesto RAG.
- `/api/concept-map`, `/api/node-description` — mappe concettuali e descrizioni dei nodi.
- `/api/rag/search`, `/api/rag/stats`, `/api/rag/reindex` — memoria vettoriale.
- `/api/rag/memory`, `/api/rag/memory/{id}`, `/api/rag/memory/cleanup` — elenco, eliminazione e pulizia dei contenuti indicizzati (pagine, chat, memoria, nodi).
