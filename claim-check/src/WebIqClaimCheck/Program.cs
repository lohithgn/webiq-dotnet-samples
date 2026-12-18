using System.Text;
using WebIqClaimCheck;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

Console.OutputEncoding = Encoding.UTF8;
using var http = AutoClient.CreateHttpClient();
return await ClaimCheckCli.RunAsync(
    args, Console.In, Console.Out, Console.Error, !Console.IsOutputRedirected,
    () => Environment.GetEnvironmentVariable("WEBIQ_API_KEY"), new AutoClient(http), cancellation.Token);
