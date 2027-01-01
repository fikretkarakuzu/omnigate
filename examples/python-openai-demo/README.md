# Python demo

The official `openai` SDK against OmniGate's built-in `MockProvider`. No provider account needed.
Requires Python 3.10 or newer.

With the stack running (`docker compose up -d --build --wait` in the repository root), create the model `mock-gpt`
and a client key:

```
docker compose run --rm api seed
```

Then, in this directory:

```
python -m venv .venv
.venv/Scripts/activate        # Windows; elsewhere: source .venv/bin/activate
pip install -r requirements.txt
```

Set `OMNIGATE_API_KEY` to the printed client key and run `python demo.py`.

| Variable | Default |
|---|---|
| `OMNIGATE_API_KEY` | none, required |
| `OMNIGATE_BASE_URL` | `http://127.0.0.1:5080/v1` |
| `OMNIGATE_ADMIN_KEY` | the development key; only used to add and remove a failing provider key for the failover demo |
