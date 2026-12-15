
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace TCP_server;

internal static class Program
{
    private const int Port = 12345;

    private static readonly ConcurrentDictionary<string, BotInfo> Bots = new();

    private static readonly object DashboardLock = new();

    private static readonly List<string> EventHistory = new();

    private static int nextBotId = 0;

    private static readonly Dictionary<int, string> BotTypes = new()
    {
        { 1, "Snöröjning" },
        { 2, "Sophämtning" }
    };

    private static readonly Dictionary<int, string> Events = new()
    {
        { 1, "Arbetet har påbörjats" },
        { 2, "Arbetet är slutfört" },
        { 3, "Försenad" },
        { 4, "Hinder upptäckt" },
        { 5, "Fordonsproblem" },
        { 6, "Nödstopp" }
    };

    private static async Task Main()
    {
        Console.Clear();

        using var cancellation = new CancellationTokenSource();

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        var listener = new TcpListener(IPAddress.Any, Port);

        try
        {
            listener.Start();
            DrawDashboard();

            while (!cancellation.IsCancellationRequested)
            {
                TcpClient client;

                try
                {
                    client = await listener.AcceptTcpClientAsync(
                        cancellation.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                _ = HandleClientAsync(client);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Serverfel: {ex.Message}");
        }
        finally
        {
            listener.Stop();
            SafeClear();
            Console.WriteLine("Servern har stoppats.");
        }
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
                        name = x.Value
                    })
                });

                string? registrationMessage = await reader.ReadLineAsync();

                if (registrationMessage == null)
                    return;

                using JsonDocument document =
                    JsonDocument.Parse(registrationMessage);

                JsonElement root = document.RootElement;

                if (root.GetProperty("type").GetString() != "register")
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

                var bot = new BotInfo
                {
                    BotId = botId,
                    BotType = botType,
                    Zone = $"Zon {zoneNumber}",
                    Endpoint = client.Client.RemoteEndPoint?.ToString() ?? "Okänd",
                    Status = "Ansluten"
                };

                Bots.TryAdd(botId, bot);
                registeredBotId = botId;

                AddEventHistory(
                    $"{DateTime.Now:HH:mm:ss} | {botId} ansluten | {botType} | {bot.Zone}");

                DrawDashboard();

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
                        continue;

                    int eventId =
                        eventRoot.GetProperty("eventId").GetInt32();

                    if (!Events.TryGetValue(eventId, out string? eventName))
                    {
                        await SendMessageAsync(stream, new
                        {
                            type = "error",
                            message = "Okänd händelse."
                        });

                        continue;
                    }

                    bot.Status = eventName;
                    bot.LastEvent = eventName;
                    bot.LastEventTime = DateTime.Now;

                    AddEventHistory(
                        $"{DateTime.Now:HH:mm:ss} | {botId} | {eventName} | {bot.Zone}");

                    DrawDashboard();

                    await SendMessageAsync(stream, new
                    {
                        type = "event_received",
                        botId,
                        eventName,
                        status = "mottagen"
                    });
                }
            }
            catch (JsonException)
            {
                AddEventHistory(
                    $"{DateTime.Now:HH:mm:ss} | Ogiltig JSON mottagen");
                DrawDashboard();
            }
            catch (IOException)
            {
                // Anslutningen stängdes.
            }
            catch (KeyNotFoundException)
            {
                AddEventHistory(
                    $"{DateTime.Now:HH:mm:ss} | Ogiltigt meddelande mottaget");
                DrawDashboard();
            }
            finally
            {
                if (registeredBotId != null &&
                    Bots.TryRemove(registeredBotId, out var bot))
                {
                    AddEventHistory(
                        $"{DateTime.Now:HH:mm:ss} | {bot.BotId} frånkopplad");

                    DrawDashboard();
                }
            }
        }
    }

    private static async Task SendMessageAsync(
        NetworkStream stream,
        object message)
    {
        string json = JsonSerializer.Serialize(message);
        byte[] data = Encoding.UTF8.GetBytes(json + "\n");

        await stream.WriteAsync(data);
    }

    private static void AddEventHistory(string message)
    {
        lock (DashboardLock)
        {
            EventHistory.Add(message);

            // Begränsa instrumentpanelens historik till de 15 senaste händelserna.
            if (EventHistory.Count > 15)
                EventHistory.RemoveAt(0);
        }
    }

    private static void DrawDashboard()
    {
        lock (DashboardLock)
        {
            SafeClear();

            Console.WriteLine("======================================================");
            Console.WriteLine("              KOMMUNAL BOTSERVER");
            Console.WriteLine("======================================================");
            Console.WriteLine($"Servertid: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            Console.WriteLine($"Anslutna botar: {Bots.Count}");
            Console.WriteLine();

            Console.WriteLine("================ ANSLUTNA BOTAR ====================");
            Console.WriteLine(
                $"{"BOT-ID",-12} {"TYP",-18} {"ZON",-12} {"STATUS",-22}");

            Console.WriteLine("------------------------------------------------------");

            if (Bots.IsEmpty)
            {
                Console.WriteLine("Inga botar är anslutna.");
            }
            else
            {
                foreach (var bot in Bots.Values.OrderBy(x => x.BotId))
                {
                    Console.WriteLine(
                        $"{bot.BotId,-12} {bot.BotType,-18} {bot.Zone,-12} {bot.Status,-22}");
                }
            }

            Console.WriteLine();
            Console.WriteLine("================ SENASTE HÄNDELSER =================");

            if (EventHistory.Count == 0)
            {
                Console.WriteLine("Inga händelser har mottagits.");
            }
            else
            {
                foreach (string item in EventHistory)
                    Console.WriteLine(item);
            }

            Console.WriteLine();
            Console.WriteLine("======================================================");
            Console.WriteLine("Instrumentpanelen uppdateras automatiskt när händelser tas emot.");
            Console.WriteLine("Tryck på Ctrl+C för att stoppa servern.");
        }
    }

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

    private sealed class BotInfo
    {
        public required string BotId { get; init; }
        public required string BotType { get; init; }
        public required string Zone { get; init; }
        public required string Endpoint { get; init; }
        public string Status { get; set; }
        public string LastEvent { get; set; } = "Ingen";
        public DateTime? LastEventTime { get; set; }
    }
}
