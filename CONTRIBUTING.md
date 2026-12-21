# Contributing to FoxMem

## Building and testing

FoxMem uses .NET 10. From the solution root:

```sh
dotnet build FoxMem.slnx
dotnet test FoxMem.slnx
```

Run the tests before opening a pull request. Add or update tests for changes to behaviour, including error paths.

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

The root EditorConfig covers formatting and selected conventions. It does not enforce every guideline, especially constructor preference and line wrapping.

## User-facing text

Use British English for application text and project documentation. Keep labels and errors short and useful. Avoid marketing copy in operational screens and avoid em dashes. Keep external protocol names, model IDs, configuration keys and other machine-readable values unchanged.

## Formatting

Run these commands from the solution root before committing changes:

```sh
dotnet format style FoxMem.slnx --diagnostics IDE0011 --severity info
dotnet format whitespace FoxMem.slnx
dotnet test FoxMem.slnx
```

## Dependencies and data

Check the licence of any dependency or model before introducing it. Keep the relevant attribution and notices with the distribution. Do not commit API keys, databases, model weights or local logs.

Do not break existing memory records or conversation history. Schema changes need a migration and tests. Keep changes to application behaviour separate from formatting-only commits where possible.
