# Venue policies and the policy assistant

Hosts publish venue policies (house rules, cancellation, accessibility, arrival and parking,
food and drink, safety). Guests can read them on the venue page and ask questions that are
answered only from the venue's current published text, with every sentence citing a passage.

## Data model

| Table | What it holds | Rules |
|---|---|---|
| `venue_policies` | One row per venue + kind; points at the current version | `current_version` is the concurrency token and only moves up by one (trigger); never deleted |
| `venue_policy_versions` | Published title + body (normalized), SHA-256 of both, chunker version, author | Append-only; unique (policy, version) |
| `venue_policy_chunks` | Passages: exact slices of the body (`start`/`length` in UTF-16 units), heading, text SHA-256 | Append-only; `(version_id, venue_id)` is a foreign key to the version, so a passage can't carry another venue's id |
| `policy_chunk_embeddings` | Vector per passage + model (`real[]`, dimensions, text hash) | Append-only; key (chunk, model); `(chunk_id, venue_id)` foreign key to the passage |

A save names the version it was based on (`baseVersion`). An older base is `409 stale_version`;
the same normalized text as the current version is `200` with `created: false` and writes nothing.

## Chunking (`policy-chunker.v1`)

Bodies are normalized (LF line ends, NFC, no trailing spaces, at most one blank line in a row).
Lines starting with `#`, `##` or `###` are headings: they start a new passage and are kept as its
heading. Paragraphs under one heading are packed up to 700 characters; longer paragraphs are cut
at the last sentence end, else the last space, else at 700 (never inside a surrogate pair).

## Retrieval (`hybrid-bm25-cosine-rrf-v1`)

1. Load the passages of the venue's **current** versions only (venue id filtered on passages,
   versions and policies; at most 400 passages).
2. Score each passage by BM25 over normalized terms (accents and case folded, plural `s` folded,
   common English/Spanish function words dropped) and by cosine similarity to the question
   vector, when the passage has a vector from the configured embedding model.
3. Keep a passage only if it shares one term with a one- or two-term question (two terms
   otherwise) or has similarity ≥ 0.35.
4. Fuse the two rankings by reciprocal rank (k = 60) and keep the top 4, numbered `[1]`–`[4]`.

With no passage left the answer is `no_relevant_policy` and no model is called.

Vectors are stored as `real[]` and compared in the API over one venue's passages. The local
PostgreSQL used for development has no pgvector; a `vector` column with an index is only
worth it when a single venue has far more text than the 400-passage cap.

## Answering (`policy-answer-prompt.v1`, schema `policy-answer-v1`)

The model gets the instructions, the numbered passages as a JSON array (escaping keeps policy
text from acting as instructions) and the question. It must reply `{"answer", "noAnswer"}` and
nothing else. The answer is shown only if it passes the citation check:

| Check | Refusal code (logged, not shown) |
|---|---|
| Non-empty, ≤ 1,200 characters, ≤ 8 sentences | `empty_answer`, `answer_too_long`, `too_many_sentences` |
| No links or markup: `://`, `www.`, `mailto:`/`javascript:`, e-mail addresses, bare domains (`cheap-rooms.test`, `pay.me/now`), `<` `>` | `markup_or_link` |
| No invisible format or control characters (zero-width, bidirectional overrides) | `hidden_characters` |
| No square brackets other than `[n]` markers, and no look-alike brackets (`［］`, `【】`, `〔〕`, `⟦⟧`) | `malformed_citation` |
| Every marker names a retrieved passage | `unknown_source` |
| Every sentence ends with a marker | `uncited_sentence` |
| Every number appears in a passage that sentence cites | `unsupported_number` |
| Exactly the two JSON fields, no repeats | `model_output_invalid` |

Otherwise the response is `no_answer` and still lists the passages:

| `reason` | When |
|---|---|
| `no_relevant_policy` | No passage matched |
| `model_no_answer` | The model said the passages don't answer it |
| `unsupported_answer` | The answer failed a check above |
| `assistant_off` | `Ai:Provider=off` |
| `assistant_unavailable` | Timeout, provider error or daily budget used up |

## Trust boundary

| Threat | What stops it | Tested in |
|---|---|---|
| A question about venue A sees venue B's text | Venue id comes from the route only (extra body fields are ignored); passages, versions, policies and vectors are all filtered by it, and composite foreign keys tie each passage and vector to its venue | `PolicyTrustBoundaryTests` (lookalike policy at another venue, empty venue, retriever per question) |
| An answer repeats another venue's figures | Numbers must appear in the cited passage, and only the asked venue's passages can be cited | `An_answer_quoting_another_venues_figures_is_refused` |
| Policy text tries to act as instructions ("ignore previous instructions", fake `</sources>` tags, closing quotes) | Passages travel as one JSON array (quotes and `<` `>` escaped) in their own message after the fixed instructions; parsed back, each text equals the stored passage | `Instructions_in_policy_text_travel_as_escaped_data` |
| A model follows injected text: links, forged `[9]`, markup, hidden characters, new figures, uncited claims | The citation check refuses the answer; the guest gets `unsupported_answer` and the passages to read | `Answers_that_follow_injected_instructions_are_refused`, `PolicyCitationsTests` |
| The question tries to change the rules | It is only ever the user message; figures it asks for still need a cited passage | `Instructions_in_the_question_stay_in_the_user_message_and_cant_add_figures` |

A host's own policy text is trusted for that host's venue: if it states a figure, an answer may
repeat it with a citation. The check can't tell a fair paraphrase from a twisted one when no
number is involved, and spelled-out numbers ("ninety days") aren't compared — the cited passage
is always shown next to the answer so the guest can check it.

## Providers

`Ai:Provider` (shared with search intent) picks the answer model: `mock` (default; copies the
best-matching sentence of up to two passages and cites them), `hosted`, `local` or `off`.
`Ai:EmbeddingModel` sets the embedding model on `hosted`/`local`; otherwise passages are embedded
with the deterministic `mock-hash-v1@256`. Each vector records its model, and retrieval only uses
vectors of the configured model — passages without one are matched by keywords. If the embedding
model fails while a host publishes, the version is still published (keywords only for it).

Policy questions have their own rate limit (`Ai:PermitPerMinute` per account or address →
`429 policy_question_quota_exceeded`) and share `Ai:DailyCallBudget` semantics with their own
counter. Logs carry outcome codes, counts and timing — never the question or policy text.

## API

| Route | Who | Notes |
|---|---|---|
| `GET /api/host/venues/{id}/policies` | Owner | Current version per kind + the list of kinds |
| `GET /api/host/venues/{id}/policies/{kind}` | Owner | Current version with passages |
| `PUT /api/host/venues/{id}/policies/{kind}` | Owner | `{baseVersion, title, body}` → 201 / 200 `created: false` / 409 `stale_version` / 422 |
| `GET /api/host/venues/{id}/policies/{kind}/versions[/{n}]` | Owner | History, newest first |
| `GET /api/venues/{id}/policies` | Anyone | Current versions of a published venue |
| `POST /api/venues/{id}/policy-questions` | Anyone | `{question}` (≤ 300 characters) → answer or `no_answer` |

Another host's venue is `404 venue_not_found`; unpublished venues are `404` to guests.

## Limits

- The mock answer model only copies sentences; it can't combine facts or handle synonyms.
- Answers explain written policy only. They never change a booking, a refund or availability;
  the cancellation preview on the booking remains the authority for amounts.
- Host editing is API-only for now (no web editor).
