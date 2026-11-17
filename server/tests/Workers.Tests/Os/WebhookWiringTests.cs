using Blocks.Genesis;
using Configuration.DomainService.Shared.Utilities;
using Configuration.DomainService.Webhooks;
using FluentAssertions;
using Identifier.DomainService.Shared;
using Microsoft.Extensions.DependencyInjection;
using Os.Worker.Consumers.Webhooks;

namespace Workers.Tests.OsHost
{
    public class WebhookWiringTests
    {
        [Theory]
        [InlineData("amqp://<username>:<password>@localhost:5672")]
        [InlineData("Endpoint=sb://ns.servicebus.windows.net/;SharedAccessKey=y")]
        public void WorkerMessageConfiguration_BindsBothWebhookQueuesOnce(string connection)
        {
            var config = Constants.WithWebhookQueues(Constants.WithWebhookQueues(IdentifierConstants.GetMessageConfiguration(connection)));

            string[] queues = [ActionConstants.WebhookQueue, WebhookJobQueue.QueueName];
            foreach (var queue in queues)
            {
                if (config.RabbitMqConfiguration is not null)
                {
                    config.RabbitMqConfiguration.ConsumerSubscriptions.Should().ContainSingle(s => s.QueueName == queue);
                }
                else
                {
                    config.AzureServiceBusConfiguration!.Queues.Should().ContainSingle(q => q == queue);
                }
            }
        }

        [Fact]
        public void RoutingTable_RoutesTheThreeWebhookMessages()
        {
            var services = new ServiceCollection();
            services.AddSingleton<IConsumer<BlocksAction>, WebhookActionConsumer>();
            services.AddSingleton<IConsumer<WebhookFanOutRetry>, WebhookFanOutRetryConsumer>();
            services.AddSingleton<IConsumer<WebhookDeliveryJob>, WebhookDeliveryJobConsumer>();

            var routes = new RoutingTable(services).Routes;

            routes.Should().ContainKeys(nameof(BlocksAction), nameof(WebhookFanOutRetry), nameof(WebhookDeliveryJob));
        }
    }
}
