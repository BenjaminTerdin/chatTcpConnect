# chatTcpConnect

Proof of concept for asynchronous TCP communication between a server and municipal bots.

## TCP protocol

Messages are UTF-8 JSON objects, one per line. A bot connection starts with an `options` response, then sends a registration:

```json
{"type":"register","botTypeId":1,"zoneNumber":2}
```

After receiving `registered`, the bot sends structured events. The server decides whether each event creates a ticket and assigns its priority:

```json
{"type":"event","eventId":5,"description":"Motorfel upptäckt","timestamp":"2026-12-16T10:00:00Z"}
```

Every accepted event updates the bot's status and last-event fields and is appended to the in-memory event history. Work started/completed events do not create tickets. Delays, obstacles, vehicle problems, and emergency stops create tickets with numeric priorities 3 (low), 4 (normal), 5 (high), and 6 (critical). Tickets are returned highest-priority first, with creation order retained for ties.

Tickets have a six-digit ID, owning bot ID, description, numeric priority, status (`open` or `closed`), and timestamp. Ticket management belongs to the server: use `-` in its console to view open tickets and enter `close [case-id]` to close one. The server records each closure in the event history. Bots do not request, create, or close tickets.

The server console shows status, port, connected bot count, and a menu for bot details, event history, and incident management. Enter `0` to stop the server. In the bot console, select a bot type and zone during registration, then choose events `1`–`6`; enter `0` to disconnect.

External requests use the same newline-delimited TCP JSON protocol, without bot registration. The server sends its initial `options` response on connection; consume that line, then send the authenticated query:

```json
{"type":"query","resource":"tickets","apiKey":"<configured-key>"}
```

`resource` can be `tickets`, `bots`, or `events`. These queries expose all server-side tickets, registered bots, or retained events; tickets include their owning bot ID. Configure the key before starting the server with `TCP_SERVER_API_KEY`. Requests are rejected when the key is not configured or does not match. This provides a future integration seam; it is not an HTTP or WordPress integration. TCP currently has no TLS, so do not send the key over an untrusted network; use a trusted network or secure tunnel.

Bot and ticket state and the complete append-only event history are held in memory and reset when the server restarts. Registered bot records remain visible after disconnect, with status `Frånkopplad`. The server console shows the most recent 15 events; the query protocol can retrieve the full retained history.

## Run and test

Run the server with `dotnet run --project TCP-server` and the bot with `dotnet run --project TCP-client`. The bot connects to port `12345`.

Run the protocol integration test with `python3 -m unittest discover -s tests -v`. It starts the server with a test API key and exercises simultaneous bot registration, all six event types, server-assigned priorities, server-console ticket closure and its history entry, authenticated external queries, and the simplified event-only client.
