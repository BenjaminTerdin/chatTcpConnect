
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace TCP_client;

internal static class Program
{
    private const int Port = 12345;

    private static async Task Main()
    {
        SafeClear();

        Console.WriteLine("Bot");

        Console.Write("\nServerns IP-adress: ");
        string? input = Console.ReadLine();

        if (!IPAddress.TryParse(input, out IPAddress? address))
        {
            Console.WriteLine("Ogiltig IP-adress.");
            return;
        }

        using var client = new TcpClient
        {
            NoDelay = true
        };

        try
        {
            Console.WriteLine($"\nAnsluter till {address}:{Port}...");

            await client.ConnectAsync(address, Port);

            NetworkStream stream = client.GetStream();

            using var reader = new StreamReader(
                stream,
                Encoding.UTF8,
                leaveOpen: true
            );

            // Ta emot tillgängliga alternativ från servern.
            string? optionsMessage = await reader.ReadLineAsync();

            if (optionsMessage == null)
            {
                Console.WriteLine("Servern kopplades från.");
                return;
            }

            using JsonDocument optionsDocument =
                JsonDocument.Parse(optionsMessage);

            JsonElement root = optionsDocument.RootElement;

            JsonElement botTypes = root.GetProperty("botTypes");
            JsonElement events = root.GetProperty("events");

            SafeClear();

            Console.WriteLine("Bot");

            Console.WriteLine("\nTillgängliga robottyper:");

            foreach (JsonElement option in botTypes.EnumerateArray())
            {
                Console.WriteLine(
                    $"{option.GetProperty("id").GetInt32()}. " +
                    $"{option.GetProperty("name").GetString()}");
            }

            Console.Write("\nVälj robottyp: ");

            if (!int.TryParse(Console.ReadLine(), out int botTypeId))
            {
                Console.WriteLine("Ogiltigt val.");
                return;
            }

            Console.Write("Ange zonnummer: ");

            if (!int.TryParse(Console.ReadLine(), out int zoneNumber) ||
                zoneNumber < 1)
            {
                Console.WriteLine("Ogiltig zon.");
                return;
            }

            // Registrera boten hos servern.
            var registration = new
            {
                type = "register",
                botTypeId,
                zoneNumber
            };

            await SendMessageAsync(stream, registration);

            string? registrationResponse = await reader.ReadLineAsync();

            if (registrationResponse == null)
            {
                Console.WriteLine("Servern kopplades från.");
                return;
            }

            using JsonDocument responseDocument =
                JsonDocument.Parse(registrationResponse);

            JsonElement response = responseDocument.RootElement;

            if (response.GetProperty("type").GetString() != "registered")
            {
                string error = response.TryGetProperty("message", out var errorMessage)
                    ? errorMessage.GetString() ?? "Registreringen misslyckades."
                    : "Registreringen misslyckades.";

                Console.WriteLine($"\nRegistreringen misslyckades: {error}");
                return;
            }

            string botName = response.GetProperty("botType").GetString() ?? "Bot";
            string botId = response.GetProperty("botId").GetString() ?? "";
            string statusMessage = "";

            while (true)
            {
                SafeClear();

                Console.WriteLine("=== BOT ===");
                Console.WriteLine("Anslutning: Ansluten");
                Console.WriteLine($"Bot: {botName} | ID: {botId}");
                if (!string.IsNullOrEmpty(statusMessage))
                    Console.WriteLine($"Status: {statusMessage}");

                Console.WriteLine("\nTillgängliga händelser:");

                foreach (JsonElement option in events.EnumerateArray())
                {
                    Console.WriteLine(
                        $"{option.GetProperty("id").GetInt32()}. " +
                        $"{option.GetProperty("name").GetString()}");
                }

                Console.WriteLine("\n0. Koppla från");

                Console.Write("\nVälj händelse: ");

                string choice = Console.ReadLine() ?? "";

                if (choice == "0")
                    break;

                if (!int.TryParse(choice, out int eventId))
                {
                    statusMessage = "Ogiltigt val.";
                    continue;
                }

                bool validEvent = events.EnumerateArray().Any(option =>
                    option.GetProperty("id").GetInt32() == eventId);

                if (!validEvent)
                {
                    statusMessage = "Okänd händelse.";
                    continue;
                }

                await SendMessageAsync(stream, new
                {
                    type = "event",
                    eventId,
                    timestamp = DateTimeOffset.UtcNow
                });

                string? eventResponse = await reader.ReadLineAsync();

                if (eventResponse == null)
                {
                    statusMessage = "Frånkopplad från servern.";
                    break;
                }

                using JsonDocument eventDocument =
                    JsonDocument.Parse(eventResponse);

                JsonElement eventResult = eventDocument.RootElement;

                if (eventResult.GetProperty("type").GetString() ==
                    "event_received")
                {
                    string eventName =
                        eventResult.GetProperty("eventName").GetString() ?? "";
                    statusMessage = $"{eventName} mottagen.";
                }
                else
                {
                    string error = eventResult.TryGetProperty("message", out var errorMessage)
                        ? errorMessage.GetString() ?? "Okänt fel."
                        : "Okänt fel.";

                    statusMessage = $"Fel: {error}";
                }
            }
        }
        catch (SocketException ex)
        {
            Console.WriteLine($"Anslutningsfel: {ex.Message}");
        }
        catch (IOException ex)
        {
            Console.WriteLine($"Kommunikationsfel: {ex.Message}");
        }
        catch (JsonException ex)
        {
            Console.WriteLine($"Ogiltigt svar från servern: {ex.Message}");
        }
        finally
        {
            Console.WriteLine("\nBoten kopplades från.");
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
}
