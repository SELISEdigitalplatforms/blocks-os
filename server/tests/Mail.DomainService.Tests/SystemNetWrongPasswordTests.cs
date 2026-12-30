using System.Net;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;
using Mail.DomainService.Entities;
using Mail.DomainService.Mails;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Mail.DomainService.Tests
{
    /// <summary>
    /// #377 H4, Example 4a: a wrong password on the System.Net.Mail transport, on the wire. A
    /// scripted plaintext SMTP server on 127.0.0.1 refuses AUTH with 535 and then MAIL FROM with
    /// 530, as Gmail, Zoho and SES do, and a real <see cref="System.Net.Mail.SmtpClient"/> talks to it.
    /// </summary>
    public sealed class SystemNetWrongPasswordTests : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<string> _commands = [];
        private Task? _server;

        private int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        private void StartServer()
        {
            _listener.Start();
            _server = Task.Run(ServeOneSessionAsync);
        }

        /// <summary>
        /// One session: greet, advertise AUTH, refuse every AUTH step with 535 and MAIL FROM with
        /// 530, accept RSET and QUIT. Anything else gets 502.
        /// </summary>
        private async Task ServeOneSessionAsync()
        {
            using var client = await _listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            await using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };

            await writer.WriteLineAsync("220 stub.local ESMTP");
            while (await reader.ReadLineAsync() is { } line)
            {
                lock (_commands) _commands.Add(line);
                var verb = line.Split(' ')[0].ToUpperInvariant();
                switch (verb)
                {
                    case "EHLO":
                        await writer.WriteLineAsync("250-stub.local");
                        await writer.WriteLineAsync("250 AUTH LOGIN PLAIN");
                        break;
                    case "AUTH":
                        await writer.WriteLineAsync("535 5.7.8 Username and Password not accepted");
                        break;
                    case "MAIL":
                        await writer.WriteLineAsync("530 5.7.0 Authentication required");
                        break;
                    case "RSET":
                        await writer.WriteLineAsync("250 OK");
                        break;
                    case "QUIT":
                        await writer.WriteLineAsync("221 bye");
                        return;
                    default:
                        await writer.WriteLineAsync("502 5.5.1 not implemented");
                        break;
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            if (_server is not null)
            {
                await Task.WhenAny(_server, Task.Delay(TimeSpan.FromSeconds(5)));
            }
        }

        private MailToBeSent AMail() => new()
        {
            ItemId = "mail-1",
            To = ["someone@example.com"],
            MailServerConfiguration = new MailServerConfiguration
            {
                Host = "127.0.0.1",
                Port = Port,
                SenderName = "Blocks",
                SenderAddress = "no-reply@example.com",
                SenderUserName = "user@example.com",
                AccountPassword = "wrong-password",
                IsEnableSnsConfiguration = false,
                SmtpClient = global::Mail.DomainService.Entities.SmtpClient.MsMailKit
            }
        };

        [Fact]
        public async Task AWrongPassword_SurfacesAs530_AndIsSmtpAuthenticationFailed()
        {
            StartServer();
            var log = new LevelLogger<MicrosoftSmtpClient>();
            var sender = new PlaintextMicrosoftSmtpClient(log);

            var result = await sender.SendAsync(AMail(), new MailBody { Subject = "s", Body = "<p>b</p>", Attachments = [] })
                .WaitAsync(TimeSpan.FromSeconds(15));

            // What System.Net actually reports for this exchange: it does not throw on the refused
            // AUTH, and the 530 at MAIL FROM is what surfaces.
            sender.Seen.Should().BeOfType<System.Net.Mail.SmtpException>()
                .Which.StatusCode.Should().Be(System.Net.Mail.SmtpStatusCode.MustIssueStartTlsFirst);
            lock (_commands)
            {
                _commands.Should().Contain(c => c.StartsWith("AUTH", StringComparison.OrdinalIgnoreCase));
                _commands.Should().Contain(c => c.StartsWith("MAIL FROM", StringComparison.OrdinalIgnoreCase));
            }

            result.Succeeded.Should().BeFalse();
            result.FailureCode.Should().Be(MailFailureCode.SmtpAuthenticationFailed);
            result.IsSmtpTransportFailure.Should().BeTrue();
            log.At(LogLevel.Error).Should().ContainSingle();
        }

        /// <summary>
        /// The production sender with the one test seam it offers: a real System.Net client pointed
        /// at the stub without TLS, which records the exception the send ends with.
        /// </summary>
        private sealed class PlaintextMicrosoftSmtpClient(ILogger<MicrosoftSmtpClient> logger)
            : MicrosoftSmtpClient(logger, new ConfigurationBuilder().Build())
        {
            public Exception? Seen { get; private set; }

            protected override INetSmtpClient CreateSmtpClient(MailServerConfiguration config) => new Recording(this, new System.Net.Mail.SmtpClient
            {
                Host = config.Host,
                Port = config.Port,
                EnableSsl = false,
                DeliveryMethod = System.Net.Mail.SmtpDeliveryMethod.Network,
                UseDefaultCredentials = false,
                Credentials = new NetworkCredential(config.SenderUserName, config.AccountPassword),
                Timeout = 10_000
            });

            private sealed class Recording(PlaintextMicrosoftSmtpClient owner, System.Net.Mail.SmtpClient client) : INetSmtpClient
            {
                public async Task SendMailAsync(System.Net.Mail.MailMessage message)
                {
                    try
                    {
                        await client.SendMailAsync(message);
                    }
                    catch (Exception ex)
                    {
                        owner.Seen = ex;
                        throw;
                    }
                }

                public void Dispose() => client.Dispose();
            }
        }
    }
}
