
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

        Console.WriteLine("==============================");
        Console.WriteLine("       KOMMUNAL BOT");
        Console.WriteLine("==============================");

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

            Console.WriteLine("==============================");
            Console.WriteLine("       BOTREGISTRERING");
            Console.WriteLine("==============================");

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

            string botId = response.GetProperty("botId").GetString() ?? "";
            string botType = response.GetProperty("botType").GetString() ?? "";
            string zone = response.GetProperty("zone").GetString() ?? "";

            // Huvudmenyn för botens händelser.
            while (true)
            {
                SafeClear();

                Console.WriteLine("================================");
                Console.WriteLine("          KOMMUNAL BOT");
                Console.WriteLine("================================");
                Console.WriteLine($"Bot-ID:  {botId}");
                Console.WriteLine($"Typ:     {botType}");
                Console.WriteLine($"Zon:     {zone}");
                Console.WriteLine("Status:  Ansluten");
                Console.WriteLine("================================");

                Console.WriteLine("\nTillgängliga händelser:");

                foreach (JsonElement option in events.EnumerateArray())
                {
                    Console.WriteLine(
                        $"{option.GetProperty("id").GetInt32()}. " +
                        $"{option.GetProperty("name").GetString()}");
                }

                Console.WriteLine("\n0. Koppla från");

                Console.Write("\nVälj händelse: ");

                string? choice = Console.ReadLine();

                if (!int.TryParse(choice, out int eventId))
                {
                    Console.WriteLine("Ogiltigt val.");
                    await Task.Delay(1000);
                    continue;
                }

                if (eventId == 0)
                    break;

                bool validEvent = events.EnumerateArray().Any(option =>
                    option.GetProperty("id").GetInt32() == eventId);

                if (!validEvent)
                {
                    Console.WriteLine("Okänd händelse.");
                    await Task.Delay(1000);
                    continue;
                }

                await SendMessageAsync(stream, new
                {
                    type = "event",
                    eventId
                });

                string? eventResponse = await reader.ReadLineAsync();

                if (eventResponse == null)
                {
                    Console.WriteLine("\nServern kopplades från.");
                    break;
                }

                using JsonDocument eventDocument =
                    JsonDocument.Parse(eventResponse);

                JsonElement eventResult = eventDocument.RootElement;

                SafeClear();

                Console.WriteLine("================================");
                Console.WriteLine("          HÄNDELSE SKICKAD");
                Console.WriteLine("================================");

                if (eventResult.GetProperty("type").GetString() ==
                    "event_received")
                {
                    Console.WriteLine(
                        $"Bot:    {eventResult.GetProperty("botId").GetString()}");

                    Console.WriteLine(
                        $"Händelse: {eventResult.GetProperty("eventName").GetString()}");

                    Console.WriteLine("Status: Mottagen av servern");
                }
                else
                {
                    string error = eventResult.TryGetProperty("message", out var errorMessage)
                        ? errorMessage.GetString() ?? "Okänt fel."
                        : "Okänt fel.";

                    Console.WriteLine($"Fel: {error}");
                }

                Console.WriteLine("================================");
                Console.WriteLine("\nTryck på Enter för att fortsätta...");

                Console.ReadLine();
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
