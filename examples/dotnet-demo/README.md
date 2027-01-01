# .NET demo

The official `OpenAI` NuGet package against OmniGate's built-in `MockProvider`. No provider account needed.

With the stack running (`docker compose up -d --build --wait` in the repository root), create the model `mock-gpt`
and a client key:

```
docker compose run --rm api seed
```

Set `OMNIGATE_API_KEY` to the printed client key and run `dotnet run` in this directory. `OMNIGATE_BASE_URL`
defaults to `http://127.0.0.1:5080/v1`.
