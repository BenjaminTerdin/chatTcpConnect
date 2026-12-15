
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace TCP_server;

internal static class Program
{
    private const int Port = 12345;

    private static async Task Main()
    {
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

            Console.WriteLine("================================");
            Console.WriteLine("       TCP CHAT SERVER");
            Console.WriteLine("================================");
            Console.WriteLine($"Listening on port {Port}");
            Console.WriteLine("Press Ctrl+C to stop.\n");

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
            Console.WriteLine($"Server error: {ex.Message}");
        }
        finally
        {
            listener.Stop();
            Console.WriteLine("\nServer stopped.");
        }
    }

    private static async Task HandleClientAsync(TcpClient client)
    {
        var endpoint = client.Client.RemoteEndPoint;

        Console.WriteLine($"[CONNECTED] {endpoint}");

        using (client)
        {
            var buffer = new byte[1024];

            try
            {
                var stream = client.GetStream();

                while (true)
                {
                    int bytesRead = await stream.ReadAsync(buffer);

                    if (bytesRead == 0)
                        break;

                    string message = Encoding.UTF8.GetString(
                        buffer, 0, bytesRead);

                    Console.WriteLine($"[{endpoint}] {message}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ERROR] {endpoint}: {ex.Message}");
            }
        }

        Console.WriteLine($"[DISCONNECTED] {endpoint}");
    }
}
