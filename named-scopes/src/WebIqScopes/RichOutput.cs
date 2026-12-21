using System.Text.Json;
using Spectre.Console;

namespace WebIqScopes;

// Interactive-terminal rendering only; redirected output keeps the plain JSON/text contract in Cli.
public static class RichOutput
{
    private static string Text(JsonElement item, string property) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(property, out var value) &&
        value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            ? Markup.Escape(value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText())
            : "[grey]-[/]";

    public static void Discover(IAnsiConsole console, JsonElement customers)
    {
        if (customers.GetArrayLength() == 0)
        {
            console.MarkupLine("[yellow]No authorized resources.[/] Check workload registration and CustomerApiAccess.");
            return;
        }
        var tree = new Tree("[bold]Authorized resources[/]");
        foreach (var customer in customers.EnumerateArray())
        {
            var node = tree.AddNode($"Customer [bold]{Text(customer, "customerId")}[/]");
            if (!customer.TryGetProperty("billingAccounts", out var accounts) || accounts.ValueKind != JsonValueKind.Array ||
                accounts.GetArrayLength() == 0)
            {
                node.AddNode("[grey]No billing accounts[/]");
                continue;
            }
            foreach (var account in accounts.EnumerateArray())
                node.AddNode($"Billing account [aqua]{Text(account, "billingAccountId")}[/]");
        }
        console.Write(tree);
        console.MarkupLine("[grey]Choose the intended account deliberately and set WEBIQ_BILLING_ACCOUNT_ID. " +
            "canWrite is a legacy billing permission, not scope-write authority.[/]");
    }

    public static void List(IAnsiConsole console, List<JsonElement> scopes)
    {
        if (scopes.Count == 0)
        {
            console.MarkupLine("[yellow]No scopes in this billing account.[/]");
            return;
        }
        var table = new Table().RoundedBorder().Title("[bold]Named scopes[/]")
            .AddColumn("Name").AddColumn(new TableColumn("Included").RightAligned())
            .AddColumn(new TableColumn("Excluded").RightAligned()).AddColumn("Updated (UTC)");
        foreach (var scope in scopes)
            table.AddRow($"[bold]{Text(scope, "name")}[/]", Text(scope, "includedSiteCount"),
                Text(scope, "excludedSiteCount"), Text(scope, "updatedAt"));
        table.Caption($"[grey]{scopes.Count} scope(s)[/]");
        console.Write(table);
    }

    public static void Get(IAnsiConsole console, string name, ScopeDefinition definition, string etag)
    {
        static Rows Sites(string[] sites, string empty) => sites.Length == 0
            ? new Rows(new Markup($"[grey]{empty}[/]"))
            : new Rows(sites.Select(site => new Markup(Markup.Escape(site))));
        var grid = new Grid().AddColumn(new GridColumn().NoWrap()).AddColumn();
        grid.AddRow(new Markup("[green]Include[/]"),
            Sites(definition.IncludeSites, "(none: all non-excluded sources)"));
        grid.AddRow(new Markup("[red]Exclude[/]"), Sites(definition.ExcludeSites, "(none)"));
        grid.AddRow(new Markup("[aqua]ETag[/]"), new Text(etag));
        console.Write(new Panel(grid).RoundedBorder().Header($"[bold] {Markup.Escape(name)} [/]"));
    }

    public static void Written(IAnsiConsole console, string etag)
    {
        console.MarkupLine($"[green]Authoring write succeeded.[/] ETag: [aqua]{Markup.Escape(etag)}[/]");
        console.MarkupLine("[yellow]Serving propagation is asynchronous; this is not a readiness signal.[/]");
    }

    public static void Deleted(IAnsiConsole console)
    {
        console.MarkupLine("[green]Scope deleted from authoring storage.[/]");
        console.MarkupLine("[yellow]Serving propagation is asynchronous.[/]");
    }

    public static void Search(IAnsiConsole console, SearchOutcome outcome)
    {
        string status = outcome.ScopeApplied is true
            ? "[green]scopeApplied: true[/]"
            : "[yellow]scopeApplied: unknown[/] [grey](the service did not report it)[/]";
        console.MarkupLine($"Search returned [bold]{outcome.ResultCount}[/] web results; {status}");
        console.MarkupLine("[grey]Retrieved content was not printed.[/]");
    }

    public static void Error(IAnsiConsole console, string message) =>
        console.MarkupLine($"[red]Error:[/] {Markup.Escape(message)}");
}
