
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TCP_server;

internal static class Program
{
    private const int Port = 12345;

    private static readonly ConcurrentDictionary<string, BotInfo> Bots = new();
    private static readonly Dictionary<string, Incident> Incidents = new();
    private static readonly PriorityQueue<string, (int Priority, long Sequence)> IncidentQueue = new();

    private static readonly object IncidentLock = new();

    private static readonly ConcurrentQueue<BotEvent> EventHistory = new();

    private static readonly string? ApiKey =
        Environment.GetEnvironmentVariable("TCP_SERVER_API_KEY");

    private static int nextBotId = 0;
    private static int nextIncidentId = 0;
    private static long nextIncidentSequence = 0;
    private static int nextEventId = 0;
    private static int uiDirty = 1;

    private static readonly Dictionary<int, string> BotTypes = new()
    {
        { 1, "Snöröjning" },
        { 2, "Sophämtning" }
    };

    private static readonly Dictionary<int, EventDefinition> Events = new()
    {
        { 1, new("Arbetet har påbörjats", false, 4) },
        { 2, new("Arbetet är slutfört", false, 4) },
        { 3, new("Försenad", true, 3) },
        { 4, new("Hinder upptäckt", true, 4) },
        { 5, new("Fordonsproblem", true, 5) },
        { 6, new("Nödstopp", true, 6) }
    };

    private static async Task Main()
    {
        using var cancellation = new CancellationTokenSource();

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        var listener = new TcpListener(IPAddress.Any, Port);
        Task? acceptTask = null;

        try
        {
            listener.Start();
            MarkUiChanged();
            acceptTask = AcceptClientsAsync(listener, cancellation.Token);
            await RunConsoleAsync(cancellation.Token);
            cancellation.Cancel();
            listener.Stop();
            await acceptTask;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Serverfel: {ex.Message}");
        }
        finally
        {
            cancellation.Cancel();
            listener.Stop();
            if (acceptTask != null)
                await acceptTask;
            SafeClear();
            Console.WriteLine("Servern har stoppats.");
        }
    }

    private static async Task AcceptClientsAsync(
        TcpListener listener,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                TcpClient client = await listener.AcceptTcpClientAsync(
                    cancellationToken);
                _ = HandleClientAsync(client);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private static async Task RunConsoleAsync(CancellationToken cancellationToken)
    {
        ServerView view = ServerView.Main;
        string statusMessage = "";

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                string prompt = view switch
                {
                    ServerView.Main => "Val: ",
                    ServerView.Incidents => "close [ärende-id] | Enter återgår: ",
                    _ => "Enter återgår till huvudmenyn: "
                };

                string? command = await ReadConsoleLineAsync(
                    view,
                    statusMessage,
                    prompt,
                    cancellationToken);

                if (command == null)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    return;
                }

                command = command.Trim();
                statusMessage = "";

                if (view == ServerView.Main)
                {
                    switch (command)
                    {
                        case "0":
                            return;
                        case "1":
                            view = ServerView.Bots;
                            break;
                        case "2":
                            view = ServerView.Events;
                            break;
                        case "-":
                            view = ServerView.Incidents;
                            break;
                        default:
                            statusMessage = "Ogiltigt val.";
                            break;
                    }
                }
                else if (view == ServerView.Incidents)
                {
                    if (command.Length == 0 || command == "0" ||
                        command.Equals("back", StringComparison.OrdinalIgnoreCase))
                    {
                        view = ServerView.Main;
                    }
                    else
                    {
                        statusMessage = CloseIncidentCommand(command);
                    }
                }
                else
                {
                    view = ServerView.Main;
                }

                MarkUiChanged();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static async Task<string?> ReadConsoleLineAsync(
        ServerView view,
        string statusMessage,
        string prompt,
        CancellationToken cancellationToken)
    {
        var input = new StringBuilder();

        if (Console.IsInputRedirected)
        {
            Interlocked.Exchange(ref uiDirty, 0);
            DrawView(view, statusMessage, prompt, "");
            Task<string?> inputTask = Task.Run(Console.ReadLine);

            while (!inputTask.IsCompleted && !cancellationToken.IsCancellationRequested)
            {
                if (Interlocked.Exchange(ref uiDirty, 0) != 0)
                    DrawView(view, statusMessage, prompt, "");

                await Task.WhenAny(
                    inputTask,
                    Task.Delay(50, cancellationToken));
            }

            if (cancellationToken.IsCancellationRequested)
                return null;

            return await inputTask;
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            if (Interlocked.Exchange(ref uiDirty, 0) != 0)
                DrawView(view, statusMessage, prompt, input.ToString());

            if (Console.KeyAvailable)
            {
                ConsoleKeyInfo key = Console.ReadKey(intercept: true);

                if (key.Key == ConsoleKey.Enter)
                {
                    Console.WriteLine();
                    return input.ToString();
                }

                if (key.Key == ConsoleKey.Backspace && input.Length > 0)
                {
                    input.Length--;
                    DrawView(view, statusMessage, prompt, input.ToString());
                }
                else if (!char.IsControl(key.KeyChar))
                {
                    input.Append(key.KeyChar);
                    Console.Write(key.KeyChar);
                }
            }

            await Task.Delay(50, cancellationToken);
        }

        return null;
    }

    private static void DrawView(
        ServerView view,
        string statusMessage,
        string prompt,
        string input)
    {
        SafeClear();

        if (view == ServerView.Main)
        {
            int connectedBots = Bots.Values.Count(bot => bot.Status == "Ansluten");
            Console.WriteLine("=== TCP-SERVER ===");
            Console.WriteLine($"Status: Körs | Port: {Port} | Anslutna bottar: {connectedBots}");
            Console.WriteLine();
            Console.WriteLine("1. Visa bottar");
            Console.WriteLine("2. Händelsehistorik");
            Console.WriteLine("-. Ärendehantering");
            Console.WriteLine("0. Avsluta");
        }
        else if (view == ServerView.Bots)
        {
            Console.WriteLine("=== BOTTAR ===");
            foreach (BotInfo bot in Bots.Values.OrderBy(bot => bot.BotId))
            {
                Console.WriteLine(
                    $"{bot.BotId} | {bot.BotType} | {bot.Zone} | {bot.Status}");
            }

            if (Bots.IsEmpty)
                Console.WriteLine("Inga botar har registrerats.");
        }
        else if (view == ServerView.Events)
        {
            Console.WriteLine("=== SENASTE HÄNDELSER ===");
            BotEvent[] events = EventHistory.TakeLast(15).ToArray();
            if (events.Length == 0)
            {
                Console.WriteLine("Inga händelser har mottagits.");
            }
            else
            {
                foreach (BotEvent item in events)
                {
                    Console.WriteLine(
                        $"{item.Timestamp.LocalDateTime:HH:mm:ss} | {item.BotId} | " +
                        $"{item.EventName}: {item.Description}");
                }
            }
        }
        else
        {
            Console.WriteLine("=== ÖPPNA ÄRENDEN ===");
            Incident[] incidents = GetIncidents()
                .Where(incident => incident.Status == "open")
                .ToArray();

            if (incidents.Length == 0)
            {
                Console.WriteLine("Inga öppna ärenden.");
            }
            else
            {
                foreach (Incident incident in incidents)
                {
                    Console.WriteLine(
                        $"{incident.TicketId} | {incident.BotId} | " +
                        $"Prioritet {incident.Priority} | {incident.Status}");
                    Console.WriteLine($"  {incident.Description}");
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(statusMessage))
        {
            Console.WriteLine();
            Console.WriteLine(statusMessage);
        }

        Console.WriteLine();
        Console.Write(prompt);
        Console.Write(input);
    }

    private static void MarkUiChanged() => Interlocked.Exchange(ref uiDirty, 1);

    private enum ServerView
    {
        Main,
        Bots,
        Events,
        Incidents
    }

    private static async Task HandleClientAsync(TcpClient client)
    {
        string? registeredBotId = null;

        using (client)
        {
            try
            {
                NetworkStream stream = client.GetStream();

                using var reader = new StreamReader(
                    stream,
                    Encoding.UTF8,
                    leaveOpen: true
                );

                // Skicka tillgängliga bottyper och händelser.
                await SendMessageAsync(stream, new
                {
                    type = "options",
                    botTypes = BotTypes.Select(x => new
                    {
                        id = x.Key,
                        name = x.Value
                    }),
                    events = Events.Select(x => new
                    {
                        id = x.Key,
                        name = x.Value.Name,
                        createsIncident = x.Value.CreatesIncident,
                        priority = x.Value.Priority
                    })
                });

                string? registrationMessage = await reader.ReadLineAsync();

                if (registrationMessage == null)
                    return;

                using JsonDocument document =
                    JsonDocument.Parse(registrationMessage);

                JsonElement root = document.RootElement;
                string? requestType = root.GetProperty("type").GetString();

                if (requestType == "query")
                {
                    await HandleExternalQueryAsync(stream, root);
                    return;
                }

                if (requestType != "register")
                    return;

                int botTypeId = root.GetProperty("botTypeId").GetInt32();
                int zoneNumber = root.GetProperty("zoneNumber").GetInt32();

                if (!BotTypes.TryGetValue(botTypeId, out string? botType) ||
                    zoneNumber < 1)
                {
                    await SendMessageAsync(stream, new
                    {
                        type = "error",
                        message = "Ogiltig robottyp eller zon."
                    });

                    return;
                }

                int id = Interlocked.Increment(ref nextBotId);
                string botId = $"bot-{id:000}";

                var bot = new BotInfo(
                    botId,
                    botType,
                    $"Zon {zoneNumber}",
                    client.Client.RemoteEndPoint?.ToString() ?? "Okänd");

                Bots.TryAdd(botId, bot);
                registeredBotId = botId;

                MarkUiChanged();

                await SendMessageAsync(stream, new
                {
                    type = "registered",
                    botId,
                    botType,
                    zone = bot.Zone,
                    status = "ansluten"
                });

                // Lyssna efter händelser från den här boten.
                string? message;

                while ((message = await reader.ReadLineAsync()) != null)
                {
                    using JsonDocument eventDocument =
                        JsonDocument.Parse(message);

                    JsonElement eventRoot = eventDocument.RootElement;
                    string? messageType =
                        eventRoot.GetProperty("type").GetString();

                    if (messageType != "event")
                    {
                        await SendMessageAsync(stream, new
                        {
                            type = "error",
                            message = "Okänd förfrågan."
                        });
                        continue;
                    }

                    int eventId =
                        eventRoot.GetProperty("eventId").GetInt32();

                    if (!Events.TryGetValue(eventId, out EventDefinition? eventDefinition))
                    {
                        await SendMessageAsync(stream, new
                        {
                            type = "error",
                            message = "Okänd händelse."
                        });

                        continue;
                    }

                    string description = eventRoot.TryGetProperty(
                        "description", out JsonElement descriptionElement) &&
                        descriptionElement.ValueKind == JsonValueKind.String
                        ? descriptionElement.GetString() ?? eventDefinition.Name
                        : eventDefinition.Name;

                    if (string.IsNullOrWhiteSpace(description))
                        description = eventDefinition.Name;

                    DateTimeOffset timestamp = DateTimeOffset.UtcNow;

                    if (eventRoot.TryGetProperty(
                            "timestamp", out JsonElement timestampElement) &&
                        timestampElement.ValueKind == JsonValueKind.String &&
                        DateTimeOffset.TryParse(
                            timestampElement.GetString(),
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.AssumeUniversal,
                            out DateTimeOffset reportedTimestamp))
                    {
                        timestamp = reportedTimestamp;
                    }

                    bot = bot with
                    {
                        Status = eventDefinition.Name,
                        LastEvent = eventDefinition.Name,
                        LastEventTime = timestamp
                    };
                    Bots[botId] = bot;

                    string? ticketId = null;

                    if (eventDefinition.CreatesIncident)
                    {
                        ticketId = AddIncident(new Incident(
                            $"{Interlocked.Increment(ref nextIncidentId):000000}",
                            botId,
                            description,
                            eventDefinition.Priority,
                            "open",
                            timestamp));
                    }

                    EventHistory.Enqueue(new BotEvent(
                        $"event-{Interlocked.Increment(ref nextEventId):000000}",
                        botId,
                        eventId,
                        eventDefinition.Name,
                        description,
                        bot.Zone,
                        timestamp,
                        ticketId));

                    MarkUiChanged();

                    await SendMessageAsync(stream, new
                    {
                        type = "event_received",
                        botId,
                        eventName = eventDefinition.Name,
                        status = "mottagen",
                        ticketId
                    });
                }
            }
            catch (JsonException)
            {
            }
            catch (IOException)
            {
                // Anslutningen stängdes.
            }
            catch (Exception ex) when (
                ex is KeyNotFoundException or InvalidOperationException or FormatException)
            {
            }
            finally
            {
                if (registeredBotId != null &&
                    Bots.TryGetValue(registeredBotId, out var bot))
                {
                    Bots[registeredBotId] = bot with { Status = "Frånkopplad" };
                    MarkUiChanged();
                }
            }
        }
    }

    private static async Task HandleExternalQueryAsync(
        NetworkStream stream,
        JsonElement request)
    {
        if (string.IsNullOrEmpty(ApiKey) ||
            !request.TryGetProperty("apiKey", out JsonElement keyElement) ||
            keyElement.ValueKind != JsonValueKind.String ||
            !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(ApiKey),
                Encoding.UTF8.GetBytes(keyElement.GetString() ?? "")))
        {
            await SendMessageAsync(stream, new
            {
                type = "error",
                code = "unauthorized",
                message = "API-nyckeln är ogiltig eller saknas."
            });
            return;
        }

        string? resource = request.TryGetProperty("resource", out JsonElement resourceElement)
            ? resourceElement.GetString()
            : null;

        object? items = resource switch
        {
            "tickets" => GetIncidents(),
            "bots" => Bots.Values.OrderBy(bot => bot.BotId).Select(bot => new
            {
                bot.BotId,
                bot.BotType,
                bot.Zone,
                bot.Status,
                bot.LastEvent,
                bot.LastEventTime
            }).ToArray(),
            "events" => EventHistory.ToArray(),
            _ => null
        };

        if (items == null)
        {
            await SendMessageAsync(stream, new
            {
                type = "error",
                message = "Okänd resurs. Använd tickets, bots eller events."
            });
            return;
        }

        await SendMessageAsync(stream, new
        {
            type = "query_result",
            resource,
            items
        });
    }

    private static string AddIncident(Incident incident)
    {
        lock (IncidentLock)
        {
            Incidents.Add(incident.TicketId, incident);
            IncidentQueue.Enqueue(
                incident.TicketId,
                (-incident.Priority, nextIncidentSequence++));
        }

        return incident.TicketId;
    }

    private static string CloseIncidentCommand(string command)
    {
        string[] parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !parts[0].Equals(
                "close",
                StringComparison.OrdinalIgnoreCase))
        {
            return "Användning: close 000001.";
        }

        if (!TryCloseIncident(parts[1], out Incident? incident, out string error))
            return error;

        return $"Ärende {incident!.TicketId} stängt.";
    }

    private static bool TryCloseIncident(
        string ticketId,
        out Incident? incident,
        out string error)
    {
        DateTimeOffset closedAt = DateTimeOffset.UtcNow;

        lock (IncidentLock)
        {
            if (!Incidents.TryGetValue(ticketId, out Incident? existing))
            {
                incident = null;
                error = "Ärendet finns inte.";
                return false;
            }

            if (existing.Status != "open")
            {
                incident = null;
                error = "Ärendet är redan stängt.";
                return false;
            }

            incident = existing with { Status = "closed" };
            Incidents[ticketId] = incident;

            string zone = Bots.TryGetValue(incident.BotId, out BotInfo? bot)
                ? bot.Zone
                : "Okänd";
            EventHistory.Enqueue(new BotEvent(
                $"event-{Interlocked.Increment(ref nextEventId):000000}",
                incident.BotId,
                0,
                "Ärende stängt",
                $"Ärende {incident.TicketId} stängt av serveroperatören",
                zone,
                closedAt,
                incident.TicketId));
        }

        error = "";
        MarkUiChanged();
        return true;
    }

    private static Incident[] GetIncidents()
    {
        lock (IncidentLock)
        {
            var incidents = new List<Incident>();
            var orderedQueue = new PriorityQueue<string, (int Priority, long Sequence)>();

            foreach (var item in IncidentQueue.UnorderedItems)
            {
                orderedQueue.Enqueue(item.Element, item.Priority);
            }

            while (orderedQueue.TryDequeue(out string? ticketId, out _) &&
                   ticketId != null)
            {
                incidents.Add(Incidents[ticketId]);
            }

            return incidents.ToArray();
        }
    }

    private static async Task SendMessageAsync(
        NetworkStream stream,
        object message)
    {
        string json = JsonSerializer.Serialize(message, JsonOptions);
        byte[] data = Encoding.UTF8.GetBytes(json + "\n");

        await stream.WriteAsync(data);
    }

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    private static void SafeClear()
    {
        try
        {
            Console.Clear();
        }
        catch
        {
            // Rensning av konsolen stöds inte i alla terminaler.
        }
    }

    private sealed record BotInfo(
        string BotId,
        string BotType,
        string Zone,
        string Endpoint,
        string Status = "Ansluten",
        string LastEvent = "Ingen",
        DateTimeOffset? LastEventTime = null);

    private sealed record EventDefinition(
        string Name,
        bool CreatesIncident,
        int Priority);

    private sealed record Incident(
        string TicketId,
        string BotId,
        string Description,
        int Priority,
        string Status,
        DateTimeOffset Timestamp);

    private sealed record BotEvent(
        string EventId,
        string BotId,
        int EventTypeId,
        string EventName,
        string Description,
        string Zone,
        DateTimeOffset Timestamp,
        string? TicketId);
}
