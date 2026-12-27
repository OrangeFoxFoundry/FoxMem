# Contributing to FoxMem

## Building and testing

FoxMem uses .NET 10. From the solution root:

```sh
dotnet build FoxMem.slnx
dotnet test FoxMem.slnx
```

Run the tests before opening a pull request. Add or update tests for changes to behaviour, including error paths.

If you change a memory prompt, search or duplicate checking, compare the [memory benchmark](docs/Benchmark.md) before and after. It needs real models, so it is separate from the tests.

## C# conventions

- Use four spaces and put opening braces on a new line. Use braces even when a statement fits on one line.
- Prefer explicit constructors for services. Store dependencies in private readonly fields.
- Use PascalCase for types, methods and properties, camelCase for local variables and parameters, and underscore-prefixed camelCase for private fields. Use PascalCase for constants and static readonly fields.
- Keep file-scoped namespaces and records where they make sense.
- Keep method declarations and calls on one line when they are readable. Wrap long lines at roughly 120 characters.
- Use `var` when the type is clear from the expression.
- Avoid unnecessary abstraction. Add interfaces where the boundary is useful or an implementation needs replacing.
- Use XML documentation for public contracts where the behaviour or constraints need explaining. Comments should explain decisions and non-obvious behaviour, not restate the code.
- Use descriptive test names. Keep the existing xUnit test framework.

Keep commits small and give each one a single purpose. Keep formatting separate from behaviour changes.

## User-facing text

Use British English for application text and project documentation. Keep labels and errors short and useful. Avoid marketing copy in operational screens and avoid em dashes. Keep external protocol names, model IDs, configuration keys and other machine-readable values unchanged.

## Formatting

Run these commands from the repository root before committing. The folder command covers the Windows launcher as well as the solution. The Linux CI job checks formatting after the build without editing files. Local builds leave your working tree alone.

Use the 120 character guide in Rider to spot unnecessary line breaks. The formatter preserves many manual breaks.

```sh
dotnet format style FoxMem.slnx --diagnostics IDE0011 --severity info
dotnet format whitespace --folder .
dotnet test FoxMem.slnx
```

## Dependencies and data

Check the licence of any dependency or model before introducing it. Keep the relevant attribution and notices with the distribution. Do not commit API keys, databases, model weights or local logs.

Do not break existing memory records or conversation history. Schema changes need a migration and tests.
