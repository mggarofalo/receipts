# embedding-runtime Specification

## Purpose

Defines the local text-embedding runtime that the API runs in its own process: how the pinned ONNX model is obtained, verified, loaded and warmed, how inference work is queued, how the background worker keeps stored vectors current, and how nearest-neighbour search stays complete while vectors are being rebuilt. Operators and Admins observe it through logs, metrics and the embedding-coverage endpoint. It does not cover what the catalog does with similarity results (see `normalized-descriptions` and `normalization-catalog`), item-template suggestions (see `item-templates`), or why vectors are left out of backups (see `portable-backup`).

## Requirements

### Requirement: Pinned model artifacts
The runtime SHALL use only the `bge-large-en-v1.5` model at upstream revision `d4aa6901d3a41ba39fb536a557fa166f842b0e09`. It SHALL consist of exactly two files: `model.onnx` (1,336,854,281 bytes, SHA-256 `69ed3f810d3b6d13f70dff9ca89966f39c0a0e877fb88211be7bcc070df2a2ce`) and `vocab.txt` (231,508 bytes, SHA-256 `07eced375cec144d27c900241f3e339478dec958f92fddbc551f295c992038a3`).

#### Scenario: Pinned files
- **WHEN** the runtime provisions the model
- **THEN** it accepts only those two files, at those exact sizes and digests

### Requirement: Download address
Each model file SHALL be fetched from `<Embeddings:BaseUrl>/<revision>/<remote path>`. The base URL SHALL default to `https://huggingface.co/BAAI/bge-large-en-v1.5/resolve`, and a trailing `/` on it SHALL be ignored. The address SHALL always name the pinned revision, never a branch.

#### Scenario: Default download address
- **WHEN** the model is downloaded with no `Embeddings:BaseUrl` set
- **THEN** `model.onnx` is fetched from `https://huggingface.co/BAAI/bge-large-en-v1.5/resolve/d4aa6901d3a41ba39fb536a557fa166f842b0e09/onnx/model.onnx`

#### Scenario: Internal mirror with a trailing slash
- **WHEN** `Embeddings__BaseUrl` is `https://mirror.local/bge/`
- **THEN** `vocab.txt` is fetched from `https://mirror.local/bge/d4aa6901d3a41ba39fb536a557fa166f842b0e09/vocab.txt`, with no doubled `/`

### Requirement: Model directory
The model files SHALL live in the directory named by `Embeddings:ModelPath` when it is set and not blank. Otherwise they SHALL live in `Receipts/models/BgeLargeEnV15` under the user's local application-data folder. When the platform has no such folder, the root SHALL fall back to `<home>/.local/share`, and then to the temp folder. The container image SHALL set `Embeddings__ModelPath=/data/models/BgeLargeEnV15`.

#### Scenario: Explicit path
- **WHEN** `Embeddings__ModelPath` is `/data/models/BgeLargeEnV15`
- **THEN** the runtime reads and writes the model files in exactly that directory

#### Scenario: No home directory
- **WHEN** `Embeddings:ModelPath` is unset and the platform resolves neither a local application-data folder nor a home folder
- **THEN** the model directory is `<temp>/Receipts/models/BgeLargeEnV15`

### Requirement: Cheap provisioned check
The model SHALL count as provisioned only when the directory holds a `.provisioned` marker whose trimmed text is exactly `sha256-v1:d4aa6901d3a41ba39fb536a557fa166f842b0e09`, and both files exist with their exact expected sizes. This check SHALL NOT hash the files. A missing directory or an unreadable marker SHALL count as not provisioned rather than raise an error.

#### Scenario: Truncated file
- **WHEN** the marker matches but `model.onnx` is one byte short
- **THEN** the model is not provisioned

#### Scenario: Legacy marker
- **WHEN** the marker holds only the revision, without the `sha256-v1:` prefix, and both file sizes match
- **THEN** the model is not provisioned, and the next provisioning pass re-verifies the files by digest

### Requirement: Automatic download in the background
When `Embeddings:AutoDownload` is true (the default) and the model is not provisioned, the API SHALL download it in the background while it serves requests normally. A file already present with the right size and SHA-256 SHALL be kept. Each downloaded file SHALL be written to `<name>.tmp` and moved to its real name only when its size and digest match. An HTTP error status SHALL fail the download. The marker SHALL be written only after every file is verified.

#### Scenario: First start on an empty volume
- **WHEN** the API starts with an empty model directory and automatic download on
- **THEN** requests are served immediately, both files are downloaded and verified, and the marker is written last

#### Scenario: Digest mismatch
- **WHEN** a downloaded `model.onnx` has the right size but a different SHA-256
- **THEN** the temp file is deleted, no `model.onnx` or marker is published, and the attempt counts as failed

#### Scenario: Same-size file without a marker
- **WHEN** `model.onnx` exists with the expected size but there is no valid marker and its digest differs
- **THEN** the file is downloaded again and replaced

### Requirement: Download time limit
Each file download SHALL be cancelled when it takes longer than `Embeddings:DownloadTimeout`, which defaults to 30 minutes. A cancelled download SHALL count as a failed attempt.

#### Scenario: Stalled connection
- **WHEN** the model host stops sending data partway through `model.onnx`
- **THEN** the download is cancelled after 30 minutes, the temp file is deleted, and a retry is scheduled

### Requirement: Download failures are retried and never stop the host
A failed provisioning attempt SHALL be logged as an error and retried. The first retry SHALL wait 15 seconds, and each later wait SHALL double, up to 30 minutes. A failure SHALL never stop the API or fail its startup. Semantic features SHALL stay unavailable until an attempt succeeds.

#### Scenario: Upstream outage
- **WHEN** the model host returns 503 on every attempt
- **THEN** the API keeps serving, and the attempts are retried after 15 s, 30 s, 60 s and so on, never more than 30 minutes apart

### Requirement: Hand-staged model without network access
When `Embeddings:AutoDownload` is false and the model is not provisioned, the runtime SHALL never contact the network. It SHALL verify the staged files at startup and then poll the directory every minute. When a staged set has the expected sizes, it SHALL check both digests and, if they match, write the marker. Semantic features SHALL then start without a restart.

#### Scenario: Files copied in after startup
- **WHEN** an operator copies verified files into the directory 10 minutes after startup
- **THEN** within about a minute the marker is written and the warmup can load the model, with no restart

### Requirement: Rejected staged files are re-checked slowly
A staged set that failed verification, and is unchanged in size and write time, SHALL be re-verified only every 30 minutes. A set whose size or write time changes SHALL be checked at the next poll. A check that errors, such as a permission failure, SHALL be retried after 1 minute. The wait SHALL double while the same set keeps erroring, up to 30 minutes.

#### Scenario: Bad copy left in place
- **WHEN** a staged `model.onnx` with the right size fails the digest check and is left unchanged
- **THEN** it is not hashed again for 30 minutes

#### Scenario: Bad copy replaced
- **WHEN** the operator replaces the bad copy with a correct file that has a new write time
- **THEN** it is verified at the next one-minute poll

### Requirement: Explicit warmup
Once the model is provisioned, the API SHALL load it and run one inference on the background lane without waiting for a real request. It SHALL check for provisioning every 5 seconds until it is provisioned. After success it SHALL log the elapsed time and the change in process working set. If warmup fails, it SHALL log an error and retry every 30 seconds. It SHALL do nothing when the model is already ready.

#### Scenario: Warmup after download
- **WHEN** the download finishes while the API is running
- **THEN** within about 5 seconds the model is loaded and exercised once, and semantic features become available

#### Scenario: Invalid provisioned model
- **WHEN** the files are provisioned but the ONNX session cannot be created
- **THEN** the runtime stays not ready, an error is logged, and warmup is retried 30 seconds later

### Requirement: Readiness means one successful inference
Semantic features SHALL count as available only after the model has loaded and completed at least one inference successfully. Provisioned files alone, or a loaded session that has not yet produced a result, SHALL NOT count. Checking readiness SHALL never load the model or wait for inference capacity. A failed load SHALL NOT be remembered, so a later attempt can succeed without a restart. After shutdown begins, the runtime SHALL report not ready.

#### Scenario: Verified files, not yet warmed
- **WHEN** the files are provisioned but no inference has completed
- **THEN** the runtime reports provisioned but not ready, and guarded callers use their fallbacks

### Requirement: Callers degrade when the model is unavailable
A direct inference request while the model cannot load SHALL fail with an error naming the model directory. Callers that use embeddings only for enrichment SHALL check readiness first and fall back. Catalog suggestions SHALL use only exact, approved-example and lexical evidence. Item-template similarity SHALL use trigram matching only. A new canonical description SHALL be stored without a vector. `/api/health` SHALL NOT depend on the model (see `api-conventions`).

#### Scenario: Suggestions before the model is ready
- **WHEN** a user asks for catalog suggestions for "MLK 2%" before the model has warmed
- **THEN** the request succeeds with exact, approved and lexical candidates only, and no semantic candidates

#### Scenario: Inference throws during suggestions
- **WHEN** the model is ready but generating the query vector throws an error other than cancellation
- **THEN** a warning is logged and the suggestions are returned without the semantic channel

### Requirement: Vector contract
Each vector SHALL be produced from at most 512 tokens, including the `[CLS]` and `[SEP]` tokens. It SHALL use the `[CLS]` token output, have 1,024 dimensions, and be L2-normalized, so cosine similarity equals the dot product.

#### Scenario: Normalized output
- **WHEN** the runtime embeds "Organic whole milk"
- **THEN** it returns 1,024 numbers whose Euclidean length is 1

### Requirement: Embedding-space fingerprint
Every stored vector SHALL carry the embedding-space fingerprint. The fingerprint SHALL combine the model name, revision, model digest, ONNX Runtime version, tokenizer assembly name and version, vocabulary digest, maximum tokens (512), pooling (`CLS`) and normalization (`l2-v1`). A change to any of these SHALL make every existing vector stale. Similarity search SHALL compare only vectors with the current fingerprint.

#### Scenario: Runtime upgrade
- **WHEN** the ONNX Runtime package is upgraded and the API restarts
- **THEN** every stored vector is stale, similarity search ignores it, and the background worker rebuilds it

### Requirement: Bounded inference scheduling
The API SHALL run at most one inference at a time per process. Work SHALL wait in two bounded lanes: requests, with capacity `Embeddings:RequestQueueCapacity` (default 32), and background work, with capacity `Embeddings:BackgroundQueueCapacity` (default 8). A capacity below 1 SHALL count as 1. Work for a full lane SHALL be rejected at once. Waiting background work SHALL NOT starve requests, and a steady stream of requests SHALL NOT starve waiting background work.

#### Scenario: Background lane full
- **WHEN** 8 background items are queued and a ninth is submitted
- **THEN** the ninth is rejected immediately and counted as rejected

#### Scenario: Requests during a rebuild
- **WHEN** the rebuild worker keeps the background lane busy and a user asks for catalog suggestions
- **THEN** the request's inference runs before the background backlog is drained

#### Scenario: Background work under request load
- **WHEN** requests keep arriving while background items wait
- **THEN** background items still complete

### Requirement: Cancelled work does not use the model
Work whose caller cancels while it is queued SHALL be dropped before it uses an inference turn. On shutdown, all queued work SHALL be cancelled.

#### Scenario: Cancelled while waiting
- **WHEN** a queued request's caller cancels before its turn
- **THEN** it never runs inference, it is counted as cancelled, and the next item takes the turn

### Requirement: Full queue falls back instead of failing
When the request lane rejects work, request-time features SHALL use their no-vector fallback instead of failing the request. Creating a canonical description, or splitting items into a new one, SHALL store the description without a vector.

#### Scenario: Burst of suggestion requests
- **WHEN** 32 requests are already waiting and another suggestion request arrives
- **THEN** that request returns non-semantic suggestions with 200 instead of an error

### Requirement: Inference telemetry
The runtime SHALL publish the meter `Receipts.Embeddings`, which the API exports with its other metrics when OTLP export is configured. The meter SHALL contain `receipts.embedding.queue.depth`, `receipts.embedding.queue.wait` (ms) and `receipts.embedding.inference.duration` (ms), each tagged `priority=request|background`. It SHALL also contain the counters `receipts.embedding.queue.cancelled` and `receipts.embedding.queue.rejected`. These metrics SHALL be per process.

#### Scenario: Rejection is visible
- **WHEN** a request is rejected because its lane is full
- **THEN** `receipts.embedding.queue.rejected` increases by 1 with `priority=request`

### Requirement: Background vector rebuild
The API SHALL run a worker that keeps stored vectors current. Each cycle SHALL take at most 50 source rows, in this order: searchable canonical descriptions, then display labels, then item templates, then receipt items, each ordered by ID. A row SHALL be eligible when it has no vector, its text changed since the vector was made, or its vector has an old fingerprint.

#### Scenario: Canonical names first
- **WHEN** a restored database has canonical descriptions and receipt items without vectors
- **THEN** no receipt item is embedded while an eligible canonical description is still waiting

### Requirement: Rows the rebuild covers
Canonical descriptions SHALL be embedded only when not `Rejected` and not empty. Display labels SHALL be embedded only on names that are not `Rejected`. Item templates and receipt items SHALL be embedded only when not soft-deleted and at least 2 characters long.

#### Scenario: Short template name
- **WHEN** an item template is named "X"
- **THEN** it is never embedded and does not count toward item coverage

#### Scenario: Rejected name
- **WHEN** a canonical description has status `Rejected`
- **THEN** the worker never embeds it

### Requirement: Rebuild keeps going while there is work
The worker SHALL do nothing while the model is not ready. While eligible rows remain, it SHALL keep running cycles until none are left. When idle, skipped or after a failure, it SHALL check again within 30 seconds. A failed cycle SHALL be logged and SHALL NOT stop the worker.

#### Scenario: Backlog drains without waiting
- **WHEN** 500 receipt items need vectors and the model is ready
- **THEN** the worker processes batch after batch until all 500 have current vectors, without waiting 30 seconds between batches

#### Scenario: Model not ready
- **WHEN** the model is still downloading
- **THEN** each cycle does no work and the worker checks again 30 seconds later

#### Scenario: Database error
- **WHEN** a cycle fails because the database is unreachable
- **THEN** the error is logged and the worker tries again 30 seconds later

### Requirement: Rebuild never writes a stale vector
Before storing a vector, the worker SHALL check that its source still has the text the vector was made from. It SHALL discard a vector whose source was deleted, rejected or changed during inference, and a later cycle SHALL pick that row up again.

#### Scenario: Rename during inference
- **WHEN** a display label changes from "Milk" to "Whole Milk" while the worker is embedding "Milk"
- **THEN** the "Milk" vector is not stored, and a later cycle embeds "Whole Milk"

### Requirement: Vectors are projections, not user changes
Writing vectors SHALL NOT create audit-log entries. It SHALL NOT change canonical names, statuses, labels, links or the name's business revision. After a cycle saves canonical or label vectors, the API SHALL publish a `NormalizedDescription` `Updated` change with its toast suppressed. After it saves template or receipt-item vectors, it SHALL publish an `ItemEmbedding` `Updated` change with its toast suppressed. A cycle that saves nothing, or fails, SHALL publish nothing.

#### Scenario: Realtime refresh without a toast
- **WHEN** a cycle stores 20 canonical vectors
- **THEN** connected clients receive one `NormalizedDescription` change with toast suppressed, and no audit entry is written

### Requirement: Display-label vectors
A canonical description with a display label SHALL have a second vector of the label text, stored with entity type `NormalizedDescriptionLabel`. A label vector SHALL count only while its stored text equals the current label and its fingerprint is current. A name's semantic similarity SHALL be the higher of its canonical and label similarities. Until a new label vector is built, the name SHALL still be found through its canonical vector.

#### Scenario: Rename keeps the name findable
- **WHEN** an Admin renames a name's label and the worker has not yet run
- **THEN** semantic search still finds the name through its canonical-name vector, and the old label vector is ignored

### Requirement: Coverage warning
At the start of a cycle, the worker SHALL count searchable canonical descriptions and how many are ready. A name SHALL be ready when its canonical vector is current and, if it has a label, its label vector is current too. When fewer than 95% are ready, the worker SHALL log one warning giving the ready count, the total and the fingerprint. It SHALL warn at most once per fingerprint per process. It SHALL NOT warn when there are no searchable names. A failure of this count SHALL NOT stop the cycle.

#### Scenario: Stale catalog after an upgrade
- **WHEN** 100 of 1,000 searchable names have current vectors
- **THEN** one warning reports 100 of 1,000 (10.0%), and later cycles in the same process do not repeat it

### Requirement: Embedding coverage endpoint
`GET /api/normalized-descriptions/embedding-coverage` SHALL return 200 with `fingerprint`, `canonicalReady`, `canonicalTotal`, `canonicalPending`, `itemReady`, `itemTotal`, `itemPending` and `isComplete`. Canonical counts SHALL use the coverage warning's readiness rule. Item counts SHALL cover eligible templates and receipt items. `isComplete` SHALL be true only when both pending counts are 0. Only an Admin SHALL call it: others get 403, and anonymous callers get 401.

#### Scenario: Rebuild in progress
- **WHEN** an Admin calls the endpoint while 30 of 200 canonical names and 400 of 5,000 items are pending
- **THEN** the response has `canonicalPending` 30, `itemPending` 400 and `isComplete` false

#### Scenario: Non-Admin
- **WHEN** a user without the Admin role calls the endpoint
- **THEN** the server returns 403

### Requirement: Nearest-neighbour results stay complete during a rebuild
When pgvector is version 0.8 or later, every nearest-neighbour query over a vector index SHALL keep scanning until it has the requested number of current-fingerprint rows, in exact distance order. The extension version SHALL be read once per process. On an older or missing extension, queries SHALL run without that setting, with one warning logged. A failed version read SHALL NOT be cached.

#### Scenario: Mostly stale catalog
- **WHEN** 60% of catalog vectors have an old fingerprint and a query asks for the 20 nearest names
- **THEN** it returns 20 current-fingerprint names when at least 20 exist

#### Scenario: Old pgvector
- **WHEN** the database reports pgvector 0.7.4
- **THEN** queries run without the iterative scan and one warning is logged for the process

### Requirement: Only the long-running API runs the pipeline
Model download, warmup and the rebuild worker SHALL run only in the long-running API host. The database tools (DbMigrator, DbSeeder, DbExporter), the API's contract-generation mode (`RECEIPTS_CONTRACT_GENERATION=1`) and its `--chatgpt-*` commands SHALL NOT start them or load the model.

#### Scenario: Seeding does not load the model
- **WHEN** DbSeeder runs against a database
- **THEN** it does not download, load or warm the embedding model
