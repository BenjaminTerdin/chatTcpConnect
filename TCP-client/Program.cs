
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace TCP_client;

internal static class Program
{
    private const int Port = 12345;

    private static async Task Main()
    {
        Console.WriteLine("==============================");
        Console.WriteLine("       TCP CHAT CLIENT");
        Console.WriteLine("==============================");

        Console.Write("Server IP address: ");
        string? input = Console.ReadLine();

        if (!IPAddress.TryParse(input, out IPAddress? address))
        {
            Console.WriteLine("Invalid IP address.");
            return;
        }

        using var client = new TcpClient
        {
            NoDelay = true
        };

        try
        {
            Console.WriteLine($"Connecting to {address}:{Port}...");

            await client.ConnectAsync(address, Port);

            Console.WriteLine("Connected to server!");
            Console.WriteLine("Type messages and press Enter to send.");
            Console.WriteLine("Press Ctrl+C to disconnect.\n");

            NetworkStream stream = client.GetStream();

            while (true)
            {
                Console.Write("> ");

                string? message = Console.ReadLine();

                if (message == null)
                    break;

                byte[] data = Encoding.UTF8.GetBytes(message);

                await stream.WriteAsync(data);
            }
        }
        catch (SocketException ex)
        {
            Console.WriteLine($"Connection error: {ex.Message}");
        }
        catch (IOException ex)
        {
            Console.WriteLine($"Communication error: {ex.Message}");
        }
        finally
        {
            Console.WriteLine("\nDisconnected.");
        }
    }
}
