# runpod-proxy

A small C# console app that sits between a local tool and
[runpod-private-llm-handler](https://github.com/illusio789/runpod-private-llm-handler).
Your tool talks plain OpenAI-style HTTP to `127.0.0.1`; the proxy Fernet-encrypts the
messages before they go to RunPod and decrypts the reply, so RunPod never stores your
prompts or completions in plaintext.

## Run

Requires the .NET 8 SDK.

```bash
export RUNPOD_API_KEY=...        # RunPod API key
export RUNPOD_ENDPOINT_ID=...    # serverless endpoint id
export PAYLOAD_KEY=...           # same Fernet key(s) as the endpoint secret (comma-separated; first encrypts)
dotnet run --project src/RunPodProxy
```

Generate a key with `python -c "from cryptography.fernet import Fernet; print(Fernet.generate_key().decode())"`.

Optional: `PROXY_PORT` (default 8080), `PROXY_HOST` (default `127.0.0.1`; use `0.0.0.0` if the client runs in Docker or on another machine), `RUNPOD_TIMEOUT_SECONDS` (default 600; cold starts can take minutes),
`MODEL_NAME` (shown by `/v1/models`).

Point your tool at `http://127.0.0.1:8080/v1` with any API key.

## Supported

- `POST /v1/chat/completions` (`messages`, `max_tokens`/`max_completion_tokens`, `temperature`, `top_p`, `response_format`).
  `stream: true` is accepted but the reply arrives as a single chunk, as the encrypted route returns whole answers.
  `usage` is zeros (not available on the encrypted route). `stop`, `n`, `seed` etc. are ignored by the handler's encrypted route.
- `POST /v1/completions` (`prompt` string, same sampling fields; replies in `text_completion` format).
  Either endpoint accepts `messages` or `prompt`. `stop` sequences are applied by the proxy (the handler ignores them).
- `GET /v1/models`

## SillyTavern

Either API mode works: **Chat Completion** (source *Custom (OpenAI-compatible)*) or **Text Completion**
(type *Generic (OpenAI-compatible)*). Server/endpoint URL: `http://127.0.0.1:8080/v1`, any API key.
Note that with Text Completion the handler does no chat templating for a bare `prompt` beyond wrapping it as one user message,
so Chat Completion usually gives better results with an instruct model like Mistral.
SillyTavern's server makes the call, so if it runs in Docker, `127.0.0.1` is the container itself: set `PROXY_HOST=0.0.0.0`
and use `http://host.docker.internal:8080/v1`.

## Console output

One line per event (time, request number, stage), e.g. `-> RunPod`, `.. RunPod status IN_QUEUE`, `<- done`, `!! failed`.
Only sizes and timings are shown, never prompt or response content. The proxy listens on loopback only.

## Tests

```bash
dotnet test
```

Covers the Fernet implementation (including a token produced by Python's `cryptography`, key rotation and tampering)
and the RunPod client (polling, failure statuses, error mapping, timeout) using a fake HTTP handler.
