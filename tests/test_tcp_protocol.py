import json
import os
from pathlib import Path
import queue
import signal
import socket
import subprocess
import threading
import time
import unittest


ROOT = Path(__file__).resolve().parents[1]
HOST = "127.0.0.1"
PORT = 12345
API_KEY = "integration-test-key"


class TcpProtocolTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        environment = os.environ.copy()
        environment["TCP_SERVER_API_KEY"] = API_KEY
        cls.server = subprocess.Popen(
            ["dotnet", "run", "--project", "TCP-server/TCP-server.csproj"],
            cwd=ROOT,
            env=environment,
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
            bufsize=1,
            start_new_session=True,
        )
        cls.server_output = queue.Queue()

        def capture_server_output():
            for line in cls.server.stdout:
                cls.server_output.put(line)

        cls.output_reader = threading.Thread(
            target=capture_server_output,
            daemon=True,
        )
        cls.output_reader.start()

        deadline = time.monotonic() + 30
        while time.monotonic() < deadline:
            if cls.server.poll() is not None:
                raise RuntimeError("TCP server exited before accepting connections")

            try:
                with socket.create_connection((HOST, PORT), timeout=0.5):
                    return
            except OSError:
                time.sleep(0.2)

        cls.server.terminate()
        cls.server.wait(timeout=5)
        raise RuntimeError("TCP server did not start in time")

    @classmethod
    def tearDownClass(cls):
        try:
            os.killpg(cls.server.pid, signal.SIGTERM)
        except ProcessLookupError:
            pass
        cls.server.wait(timeout=5)
        cls.output_reader.join(timeout=1)
        cls.server.stdin.close()
        cls.server.stdout.close()

    def send_server_input(self, *lines):
        self.server.stdin.write("\n".join(lines) + "\n")
        self.server.stdin.flush()

    def wait_for_server_output(self, expected, timeout=5):
        output = ""
        deadline = time.monotonic() + timeout
        while expected not in output and time.monotonic() < deadline:
            try:
                output += self.server_output.get(timeout=0.1)
            except queue.Empty:
                if self.server.poll() is not None:
                    break

        self.assertIn(expected, output, output)

    def open_connection(self):
        connection = socket.create_connection((HOST, PORT), timeout=3)
        connection.settimeout(3)
        stream = connection.makefile("rwb", buffering=0)
        options = self.receive(stream)
        self.assertEqual(options["type"], "options")
        self.assertEqual(
            {event["priority"] for event in options["events"]},
            {3, 4, 5, 6},
        )
        return connection, stream

    @staticmethod
    def send(stream, message):
        stream.write(json.dumps(message).encode("utf-8") + b"\n")
        return json.loads(stream.readline())

    @staticmethod
    def receive(stream):
        return json.loads(stream.readline())

    def external_query(self, resource, api_key):
        connection, stream = self.open_connection()
        try:
            return self.send(stream, {
                "type": "query",
                "resource": resource,
                "apiKey": api_key,
            })
        finally:
            stream.close()
            connection.close()

    def test_server_owned_tickets_history_and_client_event_flow(self):
        connection, stream = self.open_connection()
        second_connection, second_stream = self.open_connection()
        try:
            registered = self.send(stream, {
                "type": "register",
                "botTypeId": 1,
                "zoneNumber": 2,
            })
            self.assertEqual(registered["type"], "registered")
            bot_id = registered["botId"]

            second_registered = self.send(second_stream, {
                "type": "register",
                "botTypeId": 2,
                "zoneNumber": 4,
            })
            self.assertEqual(second_registered["type"], "registered")
            second_bot_id = second_registered["botId"]

            self.wait_for_server_output("Anslutna bottar: 2")
            self.send_server_input("1", "")
            self.wait_for_server_output("=== BOTTAR ===")
            self.wait_for_server_output(bot_id)
            self.wait_for_server_output(second_bot_id)

            started = self.send(stream, {
                "type": "event",
                "eventId": 1,
                "description": "Arbetet har startat",
                "timestamp": "2026-12-16T10:00:00Z",
            })
            self.assertEqual(started["type"], "event_received")
            self.assertIsNone(started["ticketId"])

            completed = self.send(stream, {
                "type": "event",
                "eventId": 2,
                "description": "Arbetet klart",
                "timestamp": "2026-12-16T10:00:30Z",
            })
            self.assertIsNone(completed["ticketId"])

            second_event = self.send(second_stream, {
                "type": "event",
                "eventId": 2,
                "description": "Andra botens händelse",
            })
            self.assertEqual(second_event["type"], "event_received")

            unsupported_tickets = self.send(stream, {"type": "get_tickets"})
            self.assertEqual(unsupported_tickets["type"], "error")
            unsupported_close = self.send(second_stream, {
                "type": "close_ticket",
                "ticketId": "000001",
            })
            self.assertEqual(unsupported_close["type"], "error")

            delayed = self.send(stream, {
                "type": "event",
                "eventId": 3,
                "description": "Försenat arbete",
            })
            obstacle = self.send(stream, {
                "type": "event",
                "eventId": 4,
                "description": "Hinder på vägen",
            })

            vehicle_problem = self.send(stream, {
                "type": "event",
                "eventId": 5,
                "description": "Motorfel upptäckt",
                "timestamp": "2026-12-16T10:01:00Z",
            })
            emergency_stop = self.send(stream, {
                "type": "event",
                "eventId": 6,
                "description": "Nödstopp aktiverat",
                "timestamp": "2026-12-16T10:02:00Z",
            })
            self.assertEqual(delayed["ticketId"], "000001")
            self.assertEqual(obstacle["ticketId"], "000002")
            self.assertEqual(vehicle_problem["ticketId"], "000003")
            self.assertEqual(emergency_stop["ticketId"], "000004")

            tickets = self.external_query("tickets", API_KEY)["items"]
            self.assertEqual(len(tickets), 4)
            self.assertEqual(
                [ticket["ticketId"] for ticket in tickets],
                ["000004", "000003", "000002", "000001"],
            )
            self.assertEqual([ticket["priority"] for ticket in tickets], [6, 5, 4, 3])
            self.assertTrue(all(ticket["status"] == "open" for ticket in tickets))
            self.assertTrue(all(ticket["botId"] == bot_id for ticket in tickets))

            unauthorized = self.external_query("tickets", "wrong-key")
            self.assertEqual(unauthorized["code"], "unauthorized")

            bots = self.external_query("bots", API_KEY)
            self.assertEqual(bots["type"], "query_result")
            self.assertEqual(
                {bot["botId"] for bot in bots["items"]},
                {bot_id, second_bot_id},
            )
            self.assertEqual(
                next(bot for bot in bots["items"] if bot["botId"] == bot_id)["lastEvent"],
                "Nödstopp",
            )

            for _ in range(20):
                self.send(stream, {
                    "type": "event",
                    "eventId": 1,
                    "description": "Statusuppdatering",
                    "timestamp": "2026-12-16T10:03:00Z",
                })

            history = self.external_query("events", API_KEY)
            self.assertEqual(history["type"], "query_result")
            self.assertEqual(len(history["items"]), 27)
            self.assertEqual(history["items"][0]["eventName"], "Arbetet har påbörjats")
            self.assertEqual(history["items"][0]["ticketId"], None)

            externally_fetched_tickets = self.external_query("tickets", API_KEY)
            self.assertEqual(len(externally_fetched_tickets["items"]), 4)
            self.assertEqual(
                {ticket["botId"] for ticket in externally_fetched_tickets["items"]},
                {bot_id},
            )

            second_stream.close()
            second_connection.close()

            for _ in range(20):
                bots = self.external_query("bots", API_KEY)["items"]
                second_bot = next(
                    bot for bot in bots if bot["botId"] == second_bot_id
                )
                if second_bot["status"] == "Frånkopplad":
                    break
                time.sleep(0.05)

            self.assertEqual(second_bot["status"], "Frånkopplad")

            client = subprocess.run(
                ["dotnet", "run", "--project", "TCP-client/TCP-client.csproj"],
                cwd=ROOT,
                input="127.0.0.1\n1\n3\n1\n2\n3\n4\n5\n6\n0\n",
                capture_output=True,
                text=True,
                timeout=30,
            )
            self.assertEqual(client.returncode, 0, client.stderr)
            self.assertIn("Anslutning: Ansluten", client.stdout)
            self.assertIn("Bot: Snöröjning | ID: bot-003", client.stdout)
            self.assertIn("6. Nödstopp", client.stdout)
            self.assertNotIn("Visa ärenden", client.stdout)
            self.assertNotIn("close_ticket", client.stdout)
            self.assertNotIn("Ärende skapat", client.stdout)

            final_tickets = self.external_query("tickets", API_KEY)["items"]
            self.assertEqual(len(final_tickets), 8)
            final_bots = self.external_query("bots", API_KEY)["items"]
            self.assertEqual(len(final_bots), 3)

            self.send_server_input(
                "-",
                "close 000003",
                "close 999999",
                "close 000003",
            )
            self.wait_for_server_output("Ärende 000003 stängt.")
            self.wait_for_server_output("Ärendet finns inte.")
            self.wait_for_server_output("Ärendet är redan stängt.")

            final_tickets = self.external_query("tickets", API_KEY)["items"]
            self.assertEqual(len(final_tickets), 8)
            self.assertEqual(
                next(ticket for ticket in final_tickets if ticket["ticketId"] == "000003")["status"],
                "closed",
            )
            final_history = self.external_query("events", API_KEY)["items"]
            self.assertEqual(len(final_history), 34)
            self.assertEqual(final_history[-1]["eventName"], "Ärende stängt")
            self.assertEqual(final_history[-1]["ticketId"], "000003")
            self.assertIn("stängt av serveroperatören", final_history[-1]["description"])

            self.send_server_input("", "0")
            self.assertEqual(self.server.wait(timeout=5), 0)
        finally:
            stream.close()
            connection.close()
            second_stream.close()
            second_connection.close()


if __name__ == "__main__":
    unittest.main()