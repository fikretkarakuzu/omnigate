"""The official OpenAI SDK talking to OmniGate. Only `base_url` and `api_key` differ from using OpenAI directly."""

import json
import os
import sys
import urllib.request
import uuid

from openai import OpenAI

BASE_URL = os.environ.get("OMNIGATE_BASE_URL", "http://127.0.0.1:5080/v1")
API_KEY = os.environ.get("OMNIGATE_API_KEY")
# Only the failover demo needs it, to add a failing provider key. Applications never do. Default: the development key.
ADMIN_KEY = os.environ.get("OMNIGATE_ADMIN_KEY", "dev-admin-key-for-local-use-only-0000")
MODEL = "mock-gpt"


def ask(text: str) -> list:
    return [{"role": "user", "content": text}]


def chat(client: OpenAI) -> None:
    completion = client.chat.completions.create(model=MODEL, messages=ask("Hello from Python"))
    print(f"   {completion.choices[0].message.content}")
    print(f"   {completion.usage.total_tokens} tokens")


def stream(client: OpenAI) -> None:
    print("   ", end="")
    for chunk in client.chat.completions.create(model=MODEL, messages=ask("Stream this word by word"), stream=True):
        if chunk.choices:
            print(chunk.choices[0].delta.content or "", end="", flush=True)
    print()


def cache(client: OpenAI) -> None:
    # Cached because temperature is 0. The random part makes the first request of every run a MISS.
    messages = ask(f"Cache me {uuid.uuid4().hex[:8]}")
    statuses = []
    for _ in range(2):
        response = client.chat.completions.with_raw_response.create(model=MODEL, messages=messages, temperature=0)
        statuses.append(response.headers["X-OmniGate-Cache"])
        print(f"   {statuses[-1]:4} {response.parse().choices[0].message.content}")
    assert statuses == ["MISS", "HIT"], statuses


def admin(method: str, path: str, body: dict | None = None) -> dict | None:
    request = urllib.request.Request(
        BASE_URL.removesuffix("/v1") + "/admin" + path,
        method=method,
        headers={"X-Admin-Key": ADMIN_KEY, "Content-Type": "application/json"},
        data=json.dumps(body).encode() if body else None,
    )
    with urllib.request.urlopen(request, timeout=10) as response:
        content = response.read()
    return json.loads(content) if content else None


def failover(client: OpenAI) -> None:
    # A mock key whose name ends in -429 always answers 429. Its weight puts it first in the rotation.
    name = f"demo-{uuid.uuid4().hex[:8]}-429"
    created = admin("POST", "/keys/provider", {"name": name, "provider": "Mock", "apiKey": "unused", "weight": 1000})
    try:
        for _ in range(3):  # the healthy key still gets one request in a thousand
            # The client has max_retries=0, so this only succeeds if the gateway itself fails over.
            completion = client.chat.completions.create(model=MODEL, messages=ask("Survive a 429"))
            key = next(k for k in admin("GET", "/keys")["providerKeys"] if k["id"] == created["id"])
            if key["status"] == "Cooldown":
                break
        assert key["status"] == "Cooldown", key
        print(f"   Provider key {name} answered 429 and now rests for {key['cooldownSeconds']} s.")
        print(f"   The client only saw: {completion.choices[0].message.content}")
    finally:
        admin("DELETE", f"/keys/provider/{created['id']}")


def main() -> None:
    if not API_KEY:
        sys.exit("Set OMNIGATE_API_KEY to a client key. See README.md for how to get one.")

    client = OpenAI(base_url=BASE_URL, api_key=API_KEY, max_retries=0)
    demos = [("Chat", chat), ("SSE streaming", stream), ("Prompt cache", cache), ("429 failover", failover)]
    for number, (title, demo) in enumerate(demos, start=1):
        print(f"{number}. {title}")
        demo(client)


if __name__ == "__main__":
    main()
