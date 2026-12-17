using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

if (args.Length == 0 || args.Contains("--help", StringComparer.OrdinalIgnoreCase))
{
    PrintUsage();
    return 0;
}

try
{
    var options = LoadOptions.Parse(args);
    var accounts = await LoadAccountsAsync(options.AccountsFile);
    var requestCount = checked(options.RequestsPerSecond * options.DurationSeconds);
    var requiredAccounts = (int)Math.Ceiling(requestCount / (double)options.MaxRequestsPerCustomer);
    if (accounts.Count < requiredAccounts)
    {
        throw new ArgumentException(
            $"The run needs at least {requiredAccounts} unique funded accounts for " +
            $"{requestCount} requests at no more than {options.MaxRequestsPerCustomer} requests per customer.");
    }

    using var client = new HttpClient(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        MaxConnectionsPerServer = options.MaxConcurrency
    })
    {
        BaseAddress = options.BaseUri,
        Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds)
    };

    var attempts = new ConcurrentBag<AttemptResult>();
    var runClock = Stopwatch.StartNew();
    await Parallel.ForEachAsync(
        Enumerable.Range(0, requestCount),
        new ParallelOptions { MaxDegreeOfParallelism = options.MaxConcurrency },
        async (index, cancellationToken) =>
        {
            var due = TimeSpan.FromSeconds(index / (double)options.RequestsPerSecond);
            var remaining = due - runClock.Elapsed;
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining, cancellationToken);
            }

            var scheduledAt = runClock.Elapsed;
            var account = accounts[index % accounts.Count];
            var idempotencyKey = $"load-{Guid.NewGuid():N}";
            var payload = JsonSerializer.Serialize(new
            {
                customerId = (Guid?)null,
                serviceId = options.ServiceId,
                amount = options.Amount,
                idempotencyKey,
                inquiryId = (Guid?)null,
                inputs = new Dictionary<string, string>
                {
                    [options.InputName] = account.BillerInputValue
                }
            });

            var postClock = Stopwatch.StartNew();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "api/payments")
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.AccessToken);
                using var response = await client.SendAsync(request, cancellationToken);
                postClock.Stop();

                if (!response.IsSuccessStatusCode)
                {
                    attempts.Add(new AttemptResult(
                        index,
                        scheduledAt,
                        runClock.Elapsed,
                        postClock.Elapsed,
                        null,
                        null,
                        null,
                        (int)response.StatusCode,
                        IsServerError(response.StatusCode) ? "http-error" : "rejected",
                        null,
                        null));
                    return;
                }

                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                var root = document.RootElement;
                var paymentId = root.GetProperty("paymentId").GetGuid();
                var state = root.GetProperty("state").GetString() ?? "unknown";
                var total = ReadDecimal(root, "total");

                var final = await PollForTerminalStateAsync(
                    client,
                    account.AccessToken,
                    paymentId,
                    state,
                    options,
                    runClock,
                    cancellationToken);

                attempts.Add(new AttemptResult(
                    index,
                    scheduledAt,
                    runClock.Elapsed,
                    postClock.Elapsed,
                    final.Elapsed is { } pollElapsed ? postClock.Elapsed + pollElapsed : null,
                    final.TerminalAt,
                    paymentId,
                    (int)response.StatusCode,
                    final.State,
                    total,
                    null));
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                postClock.Stop();
                attempts.Add(new AttemptResult(
                    index,
                    scheduledAt,
                    runClock.Elapsed,
                    postClock.Elapsed,
                    null,
                    null,
                    null,
                    null,
                    "transport-or-response-error",
                    null,
                    null));
            }
        });
    runClock.Stop();

    var rawOrdered = attempts.OrderBy(item => item.Index).ToArray();
    var ordered = await VerifyPaymentLedgersAsync(client, rawOrdered, accounts, Math.Min(options.MaxConcurrency, 64));
    var postLatencies = ordered.Select(item => item.PostLatency.TotalMilliseconds).Order().ToArray();
    var terminalLatencies = ordered
        .Where(item => item.EndToEndLatency is not null)
        .Select(item => item.EndToEndLatency!.Value.TotalMilliseconds)
        .Order()
        .ToArray();
    var completed = ordered.Count(item => item.State == "Completed");
    var failed = ordered.Count(item => item.State is "Failed" or "Refunded");
    var unresolved = ordered.Count(item =>
        item.PaymentId is not null &&
        item.State is not ("Completed" or "Failed" or "Refunded"));
    var rejected = ordered.Count(item => item.Outcome == "rejected");
    var httpErrors = ordered.Count(item => item.Outcome == "http-error");
    var transportErrors = ordered.Count(item => item.Outcome == "transport-or-response-error");
    var ledgerMismatches = ordered.Count(item => item.LedgerValid == false);
    var postRequestErrors = rejected + httpErrors + transportErrors;
    var walletResults = await VerifyWalletBalancesAsync(client, accounts, options.MaxConcurrency);
    var completedBySecond = Enumerable.Range(0, options.DurationSeconds)
        .Select(second => ordered.Count(item =>
            item.State == "Completed" &&
            item.TerminalAt is { } terminalAt &&
            terminalAt.TotalSeconds >= second &&
            terminalAt.TotalSeconds < second + 1))
        .ToArray();
    var targetAchieved = completed == requestCount &&
                         completedBySecond.All(count => count >= options.RequestsPerSecond) &&
                         postRequestErrors == 0 &&
                         unresolved == 0 &&
                         ledgerMismatches == 0 &&
                         walletResults.All(item => !item.Error && !item.NegativeBalance);

    var output = new
    {
        baseUrl = options.BaseUri.ToString(),
        serviceId = options.ServiceId,
        configuredRequestsPerSecond = options.RequestsPerSecond,
        durationSeconds = options.DurationSeconds,
        scheduledRequests = requestCount,
        uniqueCustomers = accounts.Count,
        maxRequestsPerCustomer = options.MaxRequestsPerCustomer,
        endToEndWallClockSeconds = runClock.Elapsed.TotalSeconds,
        targetScheduledRequestsPerSecond = options.RequestsPerSecond,
        postResponsesWithinLoadWindow = ordered.Count(item =>
            item.PostCompletedAt.TotalSeconds < options.DurationSeconds),
        postResponsesPerSecondWithinLoadWindow = ordered.Count(item =>
            item.PostCompletedAt.TotalSeconds < options.DurationSeconds) / (double)options.DurationSeconds,
        completedPaymentsBySecond = completedBySecond.Select((count, second) => new { second, count }),
        targetAchieved,
        completedPayments = completed,
        failedPayments = failed,
        unresolvedPayments = unresolved,
        rejectedRequests = rejected,
        httpErrors,
        transportOrResponseErrors = transportErrors,
        errorRate = requestCount == 0 ? 0 : (double)postRequestErrors / requestCount,
        completedPaymentsPerSecondOverLoadWindow = (double)completed / options.DurationSeconds,
        postLatencyMilliseconds = new
        {
            average = postLatencies.Length == 0 ? 0 : postLatencies.Average(),
            p50 = Percentile(postLatencies, 0.50),
            p95 = Percentile(postLatencies, 0.95),
            p99 = Percentile(postLatencies, 0.99)
        },
        endToEndTerminalLatencyMilliseconds = new
        {
            average = terminalLatencies.Length == 0 ? 0 : terminalLatencies.Average(),
            p50 = Percentile(terminalLatencies, 0.50),
            p95 = Percentile(terminalLatencies, 0.95),
            p99 = Percentile(terminalLatencies, 0.99)
        },
        completedPaymentsWithLedgerMismatch = ledgerMismatches,
        walletsChecked = walletResults.Count,
        walletReadErrors = walletResults.Count(item => item.Error),
        walletsWithNegativeBalances = walletResults.Count(item => item.NegativeBalance),
        postResponsesBySecond = Enumerable.Range(0, options.DurationSeconds)
            .Select(second => new
            {
                second,
                count = ordered.Count(item =>
                    item.PostCompletedAt.TotalSeconds >= second &&
                    item.PostCompletedAt.TotalSeconds < second + 1)
            }),
        sqlContentionAndDeadlocks = "Not observed by this HTTP-only harness; collect SQL Server counters and deadlock events separately.",
        attempts = ordered.Select(item => new
        {
            item.Index,
            scheduledSecond = (int)item.ScheduledAt.TotalSeconds,
            postCompletedSecond = (int)item.PostCompletedAt.TotalSeconds,
            postLatencyMilliseconds = item.PostLatency.TotalMilliseconds,
            endToEndLatencyMilliseconds = item.EndToEndLatency?.TotalMilliseconds,
            terminalSecond = item.TerminalAt is { } terminalAt
                ? (int?)terminalAt.TotalSeconds
                : null,
            item.PaymentId,
            item.HttpStatus,
            item.State,
            item.Total,
            item.LedgerValid
        })
    };

    var json = JsonSerializer.Serialize(output, new JsonSerializerOptions { WriteIndented = true });
    if (options.OutputFile is null)
    {
        Console.WriteLine(json);
    }
    else
    {
        await File.WriteAllTextAsync(options.OutputFile, json);
        Console.WriteLine($"Results written to {Path.GetFullPath(options.OutputFile)}");
        Console.WriteLine(
            $"Completed {completed}/{requestCount}; failed {failed}; unresolved {unresolved}; " +
            $"rejected {rejected}; errors {httpErrors + transportErrors}; " +
            $"ledger mismatches {ledgerMismatches}.");
    }

    return targetAchieved ? 0 : 2;
}
catch (Exception exception) when (exception is ArgumentException or IOException or FormatException or HttpRequestException)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

static void PrintUsage()
{
    Console.WriteLine(
        """
        PayLink local load test (production HTTP endpoints; loopback host only)

        dotnet run --project tools\PayLink.LoadTest\PayLink.LoadTest.csproj -c Release -- `
          --base-url http://127.0.0.1:8080 `
          --accounts-file C:\PayLinkQA\funded-customers.csv `
          --service-id <service-guid> --input-name meterNumber --amount 25 `
          --rps 100 --duration-seconds 60 --max-requests-per-customer 5 `
          --confirm-isolated --output C:\PayLinkQA\load-results.json

        CSV columns: customerId,accessToken,billerInputValue
        The input CSV must contain unique customer IDs and test-only JWTs for funded wallets.
        No identities, balances, transactions, or provider responses are fabricated by this tool.
        """);
}

static async Task<List<TestAccount>> LoadAccountsAsync(string path)
{
    if (!File.Exists(path))
    {
        throw new FileNotFoundException("The funded-customer CSV was not found.", path);
    }

    var lines = await File.ReadAllLinesAsync(path);
    if (lines.Length < 2)
    {
        throw new ArgumentException("The funded-customer CSV must contain a header and at least one account.");
    }

    var headers = ParseCsvLine(lines[0]);
    headers[0] = headers[0].TrimStart('\uFEFF');
    var customerIndex = Array.IndexOf(headers, "customerId");
    var tokenIndex = Array.IndexOf(headers, "accessToken");
    var inputIndex = Array.IndexOf(headers, "billerInputValue");
    if (customerIndex < 0 || tokenIndex < 0 || inputIndex < 0)
    {
        throw new ArgumentException("CSV headers must be customerId,accessToken,billerInputValue.");
    }

    var accounts = new List<TestAccount>();
    foreach (var line in lines.Skip(1).Where(item => !string.IsNullOrWhiteSpace(item)))
    {
        var columns = ParseCsvLine(line);
        var requiredIndex = Math.Max(customerIndex, Math.Max(tokenIndex, inputIndex));
        if (columns.Length <= requiredIndex ||
            !Guid.TryParse(columns[customerIndex], out var customerId) ||
            string.IsNullOrWhiteSpace(columns[tokenIndex]) ||
            string.IsNullOrWhiteSpace(columns[inputIndex]))
        {
            throw new FormatException("A customer CSV row is missing a valid ID, token, or biller input.");
        }

        accounts.Add(new TestAccount(customerId, columns[tokenIndex], columns[inputIndex]));
    }

    if (accounts.Select(item => item.CustomerId).Distinct().Count() != accounts.Count)
    {
        throw new ArgumentException("Customer IDs in the funded-customer CSV must be unique.");
    }

    return accounts;
}

static async Task<List<WalletVerification>> VerifyWalletBalancesAsync(
    HttpClient client,
    IReadOnlyList<TestAccount> accounts,
    int maxConcurrency)
{
    var results = new ConcurrentBag<WalletVerification>();
    await Parallel.ForEachAsync(
        accounts,
        new ParallelOptions { MaxDegreeOfParallelism = maxConcurrency },
        async (account, cancellationToken) =>
        {
            try
            {
                using var request = new HttpRequestMessage(
                    HttpMethod.Get,
                    $"api/accounts/customers/{account.CustomerId}/wallet");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.AccessToken);
                using var response = await client.SendAsync(request, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    results.Add(new WalletVerification(account.CustomerId, true, false));
                    return;
                }

                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                var wallet = document.RootElement;
                var available = ReadDecimal(wallet, "availableBalance");
                var held = ReadDecimal(wallet, "heldBalance");
                results.Add(new WalletVerification(account.CustomerId, false, available < 0m || held < 0m));
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                results.Add(new WalletVerification(account.CustomerId, true, false));
            }
        });

    return results.ToList();
}

static string[] ParseCsvLine(string line)
{
    var fields = new List<string>();
    var current = new StringBuilder();
    var quoted = false;
    for (var index = 0; index < line.Length; index++)
    {
        var character = line[index];
        if (character == '"')
        {
            if (quoted && index + 1 < line.Length && line[index + 1] == '"')
            {
                current.Append('"');
                index++;
            }
            else
            {
                quoted = !quoted;
            }
        }
        else if (character == ',' && !quoted)
        {
            fields.Add(current.ToString().Trim());
            current.Clear();
        }
        else
        {
            current.Append(character);
        }
    }

    if (quoted)
    {
        throw new FormatException("The funded-customer CSV contains an unterminated quoted field.");
    }

    fields.Add(current.ToString().Trim());
    return fields.ToArray();
}

static async Task<(string State, TimeSpan? Elapsed, TimeSpan? TerminalAt)> PollForTerminalStateAsync(
    HttpClient client,
    string token,
    Guid paymentId,
    string initialState,
    LoadOptions options,
    Stopwatch runClock,
    CancellationToken cancellationToken)
{
    if (IsTerminal(initialState))
    {
        return (initialState, TimeSpan.Zero, runClock.Elapsed);
    }

    var clock = Stopwatch.StartNew();
    var state = initialState;
    while (clock.Elapsed < TimeSpan.FromSeconds(options.CompletionTimeoutSeconds))
    {
        await Task.Delay(TimeSpan.FromMilliseconds(options.PollIntervalMilliseconds), cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/payments/{paymentId}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ("status-poll-error", null, null);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        state = document.RootElement.GetProperty("state").GetString() ?? "unknown";
        if (IsTerminal(state))
        {
            return (state, clock.Elapsed, runClock.Elapsed);
        }
    }

    return (state, null, null);
}

static async Task<AttemptResult[]> VerifyPaymentLedgersAsync(
    HttpClient client,
    AttemptResult[] ordered,
    IReadOnlyList<TestAccount> accounts,
    int maxConcurrency)
{
    var verified = new AttemptResult[ordered.Length];
    await Parallel.ForEachAsync(
        Enumerable.Range(0, ordered.Length),
        new ParallelOptions { MaxDegreeOfParallelism = maxConcurrency },
        async (position, cancellationToken) =>
        {
            var item = ordered[position];
            if (item.PaymentId is not { } paymentId || item.Total is not { } total)
            {
                verified[position] = item;
                return;
            }

            var expectedType = item.State switch
            {
                "Completed" => "CAPTURE",
                "Failed" or "Refunded" => "RELEASE",
                _ => null
            };
            if (expectedType is null)
            {
                verified[position] = item;
                return;
            }

            var account = accounts[item.Index % accounts.Count];
            var valid = false;
            try
            {
                valid = await HasExactlyOneLedgerEntryAsync(
                    client, account.AccessToken, paymentId, expectedType, total, cancellationToken);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                valid = false;
            }

            verified[position] = item with { LedgerValid = valid };
        });

    return verified;
}

static async Task<bool> HasExactlyOneLedgerEntryAsync(
    HttpClient client,
    string token,
    Guid paymentId,
    string expectedType,
    decimal expectedAmount,
    CancellationToken cancellationToken)
{
    using var request = new HttpRequestMessage(HttpMethod.Get, $"api/payments/{paymentId}");
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    using var response = await client.SendAsync(request, cancellationToken);
    if (!response.IsSuccessStatusCode)
    {
        return false;
    }

    using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
    var entries = document.RootElement.GetProperty("ledger").EnumerateArray()
        .Where(item => string.Equals(
            item.GetProperty("type").GetString(),
            expectedType,
            StringComparison.OrdinalIgnoreCase))
        .ToArray();
    return entries.Length == 1 && ReadDecimal(entries[0], "amount") == expectedAmount;
}

static decimal ReadDecimal(JsonElement element, string propertyName)
{
    if (!element.TryGetProperty(propertyName, out var property) || !property.TryGetDecimal(out var value))
    {
        throw new JsonException($"The API response is missing numeric field '{propertyName}'.");
    }

    return value;
}

static bool IsTerminal(string state) =>
    state is "Completed" or "Failed" or "Refunded";

static bool IsServerError(HttpStatusCode statusCode) =>
    (int)statusCode >= 500;

static double Percentile(double[] sortedValues, double percentile)
{
    if (sortedValues.Length == 0)
    {
        return 0;
    }

    var index = (int)Math.Ceiling(percentile * sortedValues.Length) - 1;
    return sortedValues[Math.Clamp(index, 0, sortedValues.Length - 1)];
}

sealed record TestAccount(Guid CustomerId, string AccessToken, string BillerInputValue);

sealed record AttemptResult(
    int Index,
    TimeSpan ScheduledAt,
    TimeSpan PostCompletedAt,
    TimeSpan PostLatency,
    TimeSpan? EndToEndLatency,
    TimeSpan? TerminalAt,
    Guid? PaymentId,
    int? HttpStatus,
    string State,
    decimal? Total,
    bool? LedgerValid)
{
    public string Outcome => State switch
    {
        "http-error" => "http-error",
        "rejected" => "rejected",
        "transport-or-response-error" => "transport-or-response-error",
        "status-poll-error" => "transport-or-response-error",
        _ => "payment"
    };
}

sealed record WalletVerification(Guid CustomerId, bool Error, bool NegativeBalance);

sealed record LoadOptions(
    Uri BaseUri,
    string AccountsFile,
    Guid ServiceId,
    string InputName,
    decimal Amount,
    int RequestsPerSecond,
    int DurationSeconds,
    int MaxRequestsPerCustomer,
    int MaxConcurrency,
    int RequestTimeoutSeconds,
    int CompletionTimeoutSeconds,
    int PollIntervalMilliseconds,
    string? OutputFile)
{
    public static LoadOptions Parse(string[] arguments)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var isolatedConfirmed = false;
        for (var index = 0; index < arguments.Length; index++)
        {
            var argument = arguments[index];
            if (argument.Equals("--confirm-isolated", StringComparison.OrdinalIgnoreCase))
            {
                isolatedConfirmed = true;
                continue;
            }

            if (!argument.StartsWith("--", StringComparison.Ordinal) || index + 1 >= arguments.Length)
            {
                throw new ArgumentException($"Invalid option: {argument}");
            }

            values[argument[2..]] = arguments[++index];
        }

        if (!isolatedConfirmed)
        {
            throw new ArgumentException("Pass --confirm-isolated only after verifying the API uses an isolated, non-production database.");
        }

        var baseUri = new Uri(Get(values, "base-url"));
        if (!baseUri.IsLoopback || baseUri.Scheme != Uri.UriSchemeHttp)
        {
            throw new ArgumentException("This harness only targets an HTTP loopback host (localhost or 127.0.0.1), never production.");
        }

        if (!baseUri.AbsoluteUri.EndsWith("/", StringComparison.Ordinal))
        {
            baseUri = new Uri(baseUri.AbsoluteUri + "/", UriKind.Absolute);
        }

        var options = new LoadOptions(
            baseUri,
            Get(values, "accounts-file"),
            Guid.Parse(Get(values, "service-id")),
            Get(values, "input-name"),
            decimal.Parse(Get(values, "amount"), CultureInfo.InvariantCulture),
            ParseInt(values, "rps", 100),
            ParseInt(values, "duration-seconds", 60),
            ParseInt(values, "max-requests-per-customer", 1),
            ParseInt(values, "max-concurrency", 500),
            ParseInt(values, "request-timeout-seconds", 30),
            ParseInt(values, "completion-timeout-seconds", 120),
            ParseInt(values, "poll-interval-ms", 1000),
            values.TryGetValue("output", out var output) ? output : null);

        if (options.ServiceId == Guid.Empty || options.Amount <= 0m ||
            options.RequestsPerSecond < 1 || options.DurationSeconds < 1 ||
            options.MaxRequestsPerCustomer < 1 || options.MaxConcurrency < 1 ||
            options.RequestTimeoutSeconds < 1 || options.CompletionTimeoutSeconds < 1 ||
            options.PollIntervalMilliseconds < 1 || string.IsNullOrWhiteSpace(options.InputName))
        {
            throw new ArgumentException("Service, amount, rate, duration, concurrency, timeout, and biller input options must be positive/non-empty.");
        }

        return options;
    }

    private static string Get(Dictionary<string, string> values, string name) =>
        values.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new ArgumentException($"Required option --{name} is missing.");

    private static int ParseInt(Dictionary<string, string> values, string name, int defaultValue) =>
        values.TryGetValue(name, out var value)
            ? int.Parse(value, CultureInfo.InvariantCulture)
            : defaultValue;
}
