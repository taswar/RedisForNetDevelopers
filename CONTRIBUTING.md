# Contributing

Thanks for helping improve *Redis for .NET Developers*. This repo holds both the free ebook and its code, so there are two kinds of contribution: fixes to the **chapter text**, and fixes to the **code**.

## Good contributions

- Typos, unclear explanations or wrong statements in a chapter.
- Bugs in a chapter's `src/` or `tests/` code, or outdated NuGet packages.
- Notes on a sample that behaves differently on Redis, Valkey or Garnet.

For a new chapter or a big restructure, open an issue first so we can agree on where it fits.

## Repo layout

- `chapter-NN/`: the chapter text (`chapter-NN-<topic>.md`), `images/`, `src/` and `tests/`.
- `classic/`: the 2015–2017 samples. They're kept as they were to match the original blog posts, so only fix them if they're broken or insecure.
- `compose.yaml`: Redis 8 by default, with `valkey` and `garnet` profiles.

## Building and testing

You need the .NET 10 SDK and Docker.

```bash
docker compose up -d
dotnet build
dotnet test
```

`dotnet test` starts Redis 8, Valkey 9 and Garnet with Testcontainers and runs every integration test against all three. To run only the tests that don't need Docker:

```bash
dotnet test --filter-not-trait "Category=Integration"
```

## Pull requests

- Keep a pull request to one chapter or one fix.
- Make sure `dotnet build` and `dotnet test` pass. CI runs both on every pull request.
- If code in a chapter's `.md` file changes, change it in `src/` too, and the other way round, so the book and the code stay the same.
- Add package versions to `Directory.Packages.props`, not to the `.csproj` files.
- Don't commit your own connection strings, passwords or hostnames. Use `localhost:6379`, and user secrets for anything else.
- Don't commit `bin/` or `obj/` folders.
- Say in the description which chapter you changed and how you tested it.

## Security

To report a vulnerability, use [private vulnerability reporting](https://github.com/taswar/RedisForNetDevelopers/security/advisories/new) instead of a public issue.

## License

By contributing, you agree that code contributions are licensed under the [MIT License](LICENSE), and contributions to the book text and images under [CC BY-NC 4.0](LICENSE-BOOK).
