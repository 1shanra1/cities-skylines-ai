using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace CitiesSkylinesAI
{
    public static class CsaiBridge
    {
        public const int Port = 47800;

        private const char FieldSeparator = '\t';

        private static readonly Dictionary<string, Func<CsaiArguments, string>> Commands = new Dictionary<string, Func<CsaiArguments, string>>
        {
            { "stats", arguments => CsaiCommands.Stats() },
            { "advance_time", arguments => CsaiCommands.AdvanceTime(arguments.Number(0)) },
            { "build_network", arguments => CsaiCommands.BuildNetwork(
                type: arguments.Text(0),
                from: arguments.Point(1),
                to: arguments.Point(3),
                previewOnly: arguments.Flag(5, "preview", "build")) },
        };

        private static TcpListener s_listener;

        public static void Start()
        {
            if (s_listener != null)
                return;
            s_listener = new TcpListener(IPAddress.Loopback, Port);
            s_listener.Start();
            new Thread(() => AnswerRequestsUntilStopped(s_listener)) { IsBackground = true, Name = "CSAI bridge" }.Start();
            Debug.Log($"[CSAI] bridge listening on 127.0.0.1:{Port}");
        }

        public static void Stop()
        {
            if (s_listener == null)
                return;
            s_listener.Stop();
            s_listener = null;
            Debug.Log("[CSAI] bridge stopped");
        }

        private static void AnswerRequestsUntilStopped(TcpListener listener)
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch (Exception e) when (e is SocketException || e is ObjectDisposedException)
                {
                    return;
                }

                try
                {
                    Answer(client.GetStream());
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
                finally
                {
                    client.Close();
                }
            }
        }

        private static void Answer(NetworkStream stream)
        {
            string request = new StreamReader(stream, Encoding.UTF8).ReadLine() ?? "";
            StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.Write(Reply(request) + "\n");
            writer.Flush();
        }

        private static string Reply(string request)
        {
            string[] fields = request.Split(FieldSeparator);
            string command = fields[0];
            CsaiArguments arguments = new CsaiArguments(fields.Skip(1).ToArray());

            if (!Commands.TryGetValue(command, out Func<CsaiArguments, string> run))
                return CsaiJson.Error($"unknown command '{command}'");
            try
            {
                return run(arguments);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return CsaiJson.Error(e.Message);
            }
        }
    }
}
