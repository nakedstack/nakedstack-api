# nakedstack-api

Backend di nakedstack (ASP.NET Core, C#): API REST, database PostgreSQL con pgvector, AI, layout delle mappe concettuali e interpretazione del markdown.

## Stack

- .NET 10 / ASP.NET Core Minimal API
- PostgreSQL 16 con estensione pgvector (accesso tramite Npgsql)
- Provider LLM compatibile OpenAI (default OpenRouter)
- Libreria tipi condivisi `nakedstack-contracts` (ProjectReference)

## Obiettivi e direzione

nakedstack e una biblioteca di conoscenza che cresce nel tempo. Il backend deve:

- permettere a ogni pagina o cartella di contenere pagine, cartelle e grafici;
- avere agenti con competenze distinte e skill riutilizzabili per creare e aggiornare contenuti;
- affidare a JEV le decisioni (intento, agente, livello di dettaglio, chiarimenti, ripresa, pertinenza RAG, azione e collocazione);
- mantenere la memoria vettoriale coerente con lo stato reale della biblioteca;
- mostrare in tempo reale chi sta lavorando (JEV, agenti, skill);
- far riprendere all'utente qualsiasi contenuto della memoria senza creare duplicati.

## Struttura

- `NakedStack.Api/Agents/` — agenti della biblioteca, catalogo, router JEV, traccia attivita e servizio di richiesta.
- `NakedStack.Api/Skills/` — skill riutilizzabili dagli agenti.
- `NakedStack.Api/Ai/` — client LLM, embeddings e JEV, prompt, parser, decisore AI per pagina e builder anteprime.
- `NakedStack.Api/ConceptMap/` — generatore, builder delle viste mappe concettuali e layout.
- `NakedStack.Api/Configuration/` — caricamento del file `.env`.
- `NakedStack.Api/Data/` — repository PostgreSQL, inizializzazione schema e accesso al database.
- `NakedStack.Api/Endpoints/` — endpoint REST per pagine, blocchi, agenti, AI, mappe concettuali e RAG.
- `NakedStack.Api/Rag/` — servizio RAG e memoria vettoriale.
- `NakedStack.Api/Rendering/` — renderer markdown e conversione markdown in blocchi.

### Agenti (`NakedStack.Api/Agents/`)

| Agente        | Classe               | Ruolo                           | Skill                                              |
| ------------- | -------------------- | ------------------------------- | -------------------------------------------------- |
| Bibliotecario | `LibrarianAgent`     | Accoglienza e orientamento      | nessuna                                            |
| Chiarimenti   | `ClarificationAgent` | Domande di chiarimento          | `ask_clarification`                                |
| Tutor         | `TutorAgent`         | Spiegazioni sulla pagina        | `search_library`                                   |
| Scrittore     | `WriterAgent`        | Contenuti della pagina          | `create_page`, `update_page`                       |
| Archivista    | `OrganizerAgent`     | Cartelle e organizzazione       | `create_folder`, `move_item`, `reorganize_library` |
| Ricercatore   | `ResearcherAgent`    | Ricerca nella biblioteca        | `search_library`, `create_page`                    |
| Ripresa       | `ResumeAgent`        | Ripresa argomenti dalla memoria | `search_library`, `create_page`                    |
| Cartografo    | `CartographerAgent`  | Mappe concettuali               | `create_graph`, `update_graph`                     |
| Memoria       | `MemoryAgent`        | Archiviazione informazioni      | `store_information`                                |
| Moderatore    | `GuardianAgent`      | Tono e rispetto                 | nessuna                                            |

Altri componenti:

- `IAgent` — contratto di un agente (`Info`, `RequiresPage`, `HandleAsync`).
- `AgentRegistry` — catalogo degli agenti registrati come `IAgent`.
- `AgentRouter` — classifica l'intento con JEV, applica i predicati (argomento, pertinenza alla pagina, chiarimenti, ripresa) e sceglie l'agente.
- `MessageIntentDecider` — classifica ogni messaggio in `greeting`, `request`, `question`, `answer`, `insult`, `other`.
- `TopicScopeDecider` — decide con JEV se il messaggio e fuori tema rispetto alla pagina aperta e se creare una pagina dedicata; in tal caso la pagina aperta viene dimenticata e i suoi chunk esclusi dalla ricerca.
- `DetailLevelDecider` — decide con JEV il livello di dettaglio (`base`, `intermedio`, `avanzato`).
- `PagePlacementDecider` — decide con JEV dove collocare pagine, cartelle e grafici.
- `PageTopicMatcher` — trova una pagina esistente sullo stesso argomento verificando con JEV la pertinenza del candidato e confrontando il titolo.
- `ParentPageIntegrationDecider` — decide con JEV come integrare il nuovo contenuto rispetto alla pagina genitore: `expand_existing`, `append_parent`, `child_page`, `separate_page`, `answer_only`.
- `PageContentIntegrator` — applica la decisione di integrazione: aggiorna la pagina genitore, crea una pagina figlia collegata o crea una pagina separata.
- `RelatedPageContentDecider` — dopo l'azione principale, verifica le altre pagine correlate e decide con JEV se aggiornarne il contenuto o aggiungere un collegamento.
- `PageLinkService` — mantiene i collegamenti tra pagine nel contenuto: blocchi `subpage` genitore-figlia, aggiornamento titoli, collegamenti tra pagine correlate e rimozione dei link a pagine eliminate definitivamente.
- `ContentProfileService` — genera e mantiene il profilo di pagine e cartelle (sintesi, tag, temi, argomenti, parole chiave, sinonimi, entita, tipi di contenuto, toni, riflessioni, domande, domande aperte, prerequisiti, argomenti correlati, casi d'uso, esempi, rischi, prossimi passi, fonti, suggerimenti di collocazione, cosa non appartiene, pubblico, difficolta, lingua, stato, concetti chiave, glossario, errori comuni, buone pratiche, anti-pattern, confronti, storia, standard, strumenti, tecnologie, linguaggi, framework, librerie, comandi, formule, snippet, strutture dati, algoritmi, pattern, architetture, sicurezza, prestazioni, test, deployment, troubleshooting, FAQ, checklist, criteri di decisione, compromessi, limiti, alternative, dipendenze, compatibilita, versioni, licenze, costi, complessita, percorso di apprendimento, esercizi, progetti, riferimenti, alias, abbreviazioni, acronimi, metriche, benchmark, controesempi, analogie, citazioni, problemi aperti, direzioni di ricerca, etica, normative, accessibilita, scalabilita, affidabilita, osservabilita, manutenibilita, usabilita, interoperabilita, portabilita, estensibilita, modularita, riusabilita, testabilita, documentazione, community, ecosistema, stabilita, popolarita, adozione, curva di apprendimento) e lo usa per aiutare JEV.
- `PageAiDecider` — decide con JEV l'azione sulla pagina (`chat`, `append`, `rewrite`, `generate`).
- `AskService` — esegue la pipeline completa di una richiesta.
- `WorkTrace` — raccoglie le fasi di lavoro (`WorkStep`) e le notifica in tempo reale.
- `AgentContext` — contesto della richiesta (messaggio, storico, pagina, blocchi, memoria ripresa, traccia).
- `AgentResult` — esito dell'agente (risposta, blocchi, anteprima, domanda, pagina collegata, skill, traccia).

### Skill (`NakedStack.Api/Skills/`)

| Skill                | Classe                   | Descrizione                                                                                                          |
| -------------------- | ------------------------ | -------------------------------------------------------------------------------------------------------------------- |
| `search_library`     | `SearchLibrarySkill`     | Cerca nella memoria vettoriale i passaggi piu pertinenti.                                                            |
| `create_page`        | `CreatePageSkill`        | Crea una nuova pagina con titolo, contenuto e posizione nell'albero, poi verifica l'organizzazione della biblioteca. |
| `create_folder`      | `CreateFolderSkill`      | Crea una nuova cartella per organizzare pagine e grafici.                                                            |
| `move_item`          | `MoveItemSkill`          | Sposta una pagina, una cartella o un grafico in un'altra cartella o in radice.                                       |
| `reorganize_library` | `ReorganizeLibrarySkill` | Analizza la struttura e sposta pagine, cartelle e grafici in cartelle coerenti con i temi.                           |
| `update_page`        | `UpdatePageSkill`        | Aggiunge, modifica o riscrive i blocchi di una pagina esistente.                                                     |
| `create_graph`       | `CreateGraphSkill`       | Genera una nuova mappa concettuale e la colloca nella pagina indicata.                                               |
| `update_graph`       | `UpdateGraphSkill`       | Aggiunge concetti o relazioni a una mappa concettuale esistente.                                                     |
| `ask_clarification`  | `ClarificationSkill`     | Formula una domanda all'utente con opzioni di risposta.                                                              |
| `store_information`  | `StoreInformationSkill`  | Salva nella memoria vettoriale l'informazione fornita dall'utente.                                                   |

## Flusso di una richiesta

1. `POST /api/ai/ask` o `POST /api/ai/ask/stream` riceve `AskRequest`.
2. `AskService` carica pagina e blocchi (se `pageId` e presente) e il contenuto della memoria (se `memoryId` e presente).
3. `DetailLevelDecider` decide il livello di dettaglio con JEV.
4. `AgentRouter` classifica l'intento con `MessageIntentDecider` e applica le regole:
   - insulto -> `GuardianAgent`;
   - risposta autonoma -> `MemoryAgent`;
   - saluto o altro -> `LibrarianAgent`;
   - senza pagina e senza argomento -> `LibrarianAgent`;
   - richiesta ambigua o incompleta -> `ClarificationAgent`;
   - ripresa dalla memoria -> `ResumeAgent`;
   - altrimenti scelta JEV tra Tutor, Scrittore, Archivista, Ricercatore, Cartografo, Ripresa.
5. L'agente esegue le proprie skill e restituisce `AgentResult`.
6. `AskService` costruisce `AskResponse` con risposta, blocchi renderizzati, fonti, domanda, pagina collegata, esito skill e traccia attivita.

## Organizzazione della biblioteca

- `CreatePageSkill` esegue `ReorganizeLibrarySkill` dopo ogni creazione di pagina.
- `ReorganizeLibrarySkill` usa JEV per decidere se la biblioteca ha bisogno di riorganizzazione.
- Se serve, il modello propone un piano con nuove cartelle e spostamenti; le skill creano le cartelle e spostano pagine, cartelle e grafici.
- Le cartelle esistenti vengono riusate se il nome e coerente con il tema; altrimenti vengono create nuove cartelle.
- `MoveItemSkill` valida l'esistenza di elemento e destinazione e impedisce cicli (cartella dentro se stessa o un suo discendente).
- `OrganizerAgent` sceglie con JEV tra `create_folder`, `move_item` e `reorganize_library`.

## Chiarimenti con opzioni

- `ClarificationAgent` usa `ClarificationSkill` per generare una domanda con 2-4 opzioni.
- `LibrarianAgent` propone opzioni di orientamento senza pagina e con pagina aperta.
- `AgentQuestion` contiene `Prompt`, `Options` (`AgentQuestionOption`) e `AllowFreeText`.
- Il frontend mostra le opzioni come pulsanti e invia la scelta come nuovo messaggio.

## Ripresa dalla memoria

- `AskRequest.MemoryId` identifica il contenuto da riprendere.
- `AskService` carica `RagMemoryItem` e lo passa come `MemoryContext`, `MemoryTitle`, `MemorySourceType`, `MemoryPageId`.
- `ResumeAgent` cerca la pagina esistente (pagina collegata, ricerca vettoriale, confronto titolo).
- Se la pagina esiste, la segnala con `RelatedPage` senza creare duplicati.
- Se non esiste, continua la conversazione nel modale usando il contenuto della memoria e propone opzioni ("Approfondisci in chat", "Crea una pagina su questo argomento", "Fai un esempio", "Riassumi").
- La pagina viene creata solo se l'utente lo chiede, usando il contenuto esistente della memoria.
- I titoli vengono ripuliti da prefissi come "Riprendiamo l'argomento" e dalla forma di domanda.
- Per tutte le tipologie di memoria gli approfondimenti vengono integrati nel contenuto selezionato, senza creare nuove memorie chat:
  - `chat` e `memory`: aggiornamento del chunk selezionato (`RagService.IntegrateMemoryAsync`);
  - `node`: aggiornamento della descrizione del nodo e reindicizzazione del chunk;
  - `page`: aggiunta di nuovi blocchi alla pagina selezionata e reindicizzazione.

## Memoria vettoriale

- `rag_chunks` contiene `source_type`: `page`, `chat`, `memory`, `node`.
- `RagService` indicizza pagine, risposte chat, informazioni utente e descrizioni dei nodi.
- `RagRepository.SearchAsync` esclude chunk di pagine eliminate, mappe eliminate e versioni vecchie delle mappe.
- `RagService.IndexPageAsync` elimina solo i chunk `page` della pagina, preservando chat e memoria collegate.
- Modifiche a pagina o blocchi reindicizzano la pagina.
- Eliminazione logica di una pagina: rimuove i chunk del sottoalbero.
- Ripristino di una pagina: ripristina il sottoalbero e reindicizza.
- Eliminazione definitiva di una pagina: elimina il sottoalbero (cascade su blocchi e chunk).
- Nuova versione di una mappa: rimuove i chunk dei nodi delle versioni precedenti.
- Eliminazione di una mappa: rimuove i chunk dei nodi; il ripristino li reindicizza.
- `DeleteOrphansAsync` elimina chunk di pagine eliminate/mancanti, mappe eliminate/mancanti e versioni vecchie.

## Traccia attivita e streaming

- `WorkTrace` raccoglie `WorkStep` con `kind` (`jev`, `agent`, `subagent`, `skill`), `id`, `name`, `detail`, `status`, `durationMs`.
- `POST /api/ai/ask/stream` risponde con `text/event-stream`:
  - eventi `step` in tempo reale;
  - evento `result` con `AskResponse` completo;
  - evento `error` in caso di problemi.
- `AskResponse.Activity` contiene la traccia completa anche nella risposta non streaming.

## Blocchi e tabelle

- `BlockTypes` include `table`.
- `BlockContent.Table` contiene le righe della tabella (`List<List<string>>`, la prima riga e l'intestazione).
- `MarkdownBlocks` converte il markdown in blocchi dell'editor: paragrafi, titoli, liste, codice e tabelle.
- `BlockPrompts` supporta i blocchi `table` nei prompt AI.
- `BlocksRepository` legge, normalizza e unisce il contenuto delle tabelle; il testo viene indicizzato nella memoria.

## Schema database

- `pages` — `kind` (`page` o `folder`), `parent_id`, `folder_profile` JSONB (profilo di pagine e cartelle), `deleted_at`.
- `blocks` — blocchi della pagina, `content` JSONB (incluso `table`).
- `concept_maps` — `topic_id`, `language`, `version`, `payload`, `parent_page_id`, `deleted_at`, `deleted_with_page` (mappa eliminata insieme alla pagina genitore).
- `node_descriptions` — cache descrizioni dei nodi.
- `rag_chunks` — `source_type`, `source_id`, `page_id`, `title`, `content`, `embedding vector(1024)`.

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

- `/api/pages` — albero pagine, preferiti, cestino, antenati, profilo cartella (`GET /api/pages/{id}/profile`), creazione, modifica, eliminazione logica/definitiva, ripristino.
- `/api/blocks` — creazione, modifica, riordino, sostituzione e cancellazione blocchi; ogni mutazione reindicizza la pagina.
- `/api/agents` — catalogo degli agenti e delle loro skill.
- `/api/ai/ask` — richiesta unificata all'assistente; con `memoryId` riprende un contenuto della memoria.
- `/api/ai/ask/stream` — come `/api/ai/ask` ma con streaming SSE degli eventi `step`, `result`, `error`.
- `/api/pages/{id}/ai`, `/api/pages/{id}/ai/apply`, `/api/pages/{id}/ai/inline` — AI di pagina e inline.
- `/api/chat`, `/api/pages/{id}/chat`, `/api/node-chat` — chat con contesto RAG.
- `/api/concept-map`, `/api/node-description` — mappe concettuali e descrizioni dei nodi.
- `/api/rag/search`, `/api/rag/stats`, `/api/rag/reindex` — memoria vettoriale.
- `/api/rag/memory`, `/api/rag/memory/{id}`, `/api/rag/memory/cleanup` — elenco (con `ContentBlocks` interpretati per il rendering), eliminazione e pulizia dei contenuti indicizzati.

## Come estendere

### Aggiungere un agente

1. Implementare `IAgent` in `NakedStack.Api/Agents/`.
2. Registrare il tipo concreto e `IAgent` in `Program.cs`.
3. Aggiungere descrizione e skill in `AgentInfo`; il router JEV lo include automaticamente.

### Aggiungere una skill

1. Implementare `ILibrarySkill` in `NakedStack.Api/Skills/`.
2. Registrarla in `Program.cs`.
3. Iniettarla negli agenti che la usano e dichiararla in `AgentInfo.Skills`.

### Aggiungere un blocco

1. Aggiungere il tipo in `BlockTypes` e i campi in `BlockContent` (contratti).
2. Gestire serializzazione, normalizzazione e merge in `BlocksRepository` e `BlockPrompts`.
3. Aggiungere il componente frontend e registrarlo in `registry.ts`, `blockIcons.tsx` e `CommandMenu.tsx`.
