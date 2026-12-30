using Blocks.Genesis;

namespace Configuration.DomainService.Shared.Utilities
{
    public static class Constants
    {
        public static MessageConfiguration GetMessageConfiguration(string messageConnectionString)
        {
            var provider = GetProvider(messageConnectionString);

            return provider switch
            {
                RabbitMqProvider => CreateRabbitMqConfiguration(),
                _ => CreateAzureServiceBusConfiguration()
            };
        }

        private static string GetProvider(string messageConnectionString)
        {
            if (Uri.TryCreate(messageConnectionString, UriKind.Absolute, out var uri) &&
                (uri.Scheme.Equals("amqp", StringComparison.OrdinalIgnoreCase) ||
                 uri.Scheme.Equals("amqps", StringComparison.OrdinalIgnoreCase)))
            {
                return RabbitMqProvider;
            }

            return DefaultProvider;
        }

        private static MessageConfiguration CreateRabbitMqConfiguration()
        {
            return new MessageConfiguration
            {
                RabbitMqConfiguration = new RabbitMqConfiguration
                {
                    ConsumerSubscriptions = [],
                }
            };
        }

        private static MessageConfiguration CreateAzureServiceBusConfiguration()
        {
            return new MessageConfiguration
            {
                AzureServiceBusConfiguration = new AzureServiceBusConfiguration
                {
                    Queues = [],
                    Topics = []
                }
            };
        }

        public const string AuthenticationQueue = "blocks_authentication_listener";
        public const string DefaultMfaTemplateName = "MfaViaEmail";
        public const string DefaultMfaTemplateId = "0b121378-3c3d-44f3-a855-9da08cbef48c";
        public const string StorageQueue = "blocks_storage_listener";

        /// <summary>
        /// Carries <c>BuiltInNotificationConfigurationChangedEvent</c> from Api to blocks-os-worker. The worker
        /// is the only host that binds it (see <see cref="WithNotificationConfigurationQueue"/>).
        /// </summary>
        public const string NotificationConfigurationQueue = "blocks_os_notification_config_listener";

        /// <summary>
        /// Carries <c>EmailTemplateCopyCommand</c> (SPEC33) from Api to blocks-os-worker. The worker is the only host
        /// that binds it (see <see cref="WithEmailTemplateQueue"/>).
        /// </summary>
        public const string EmailTemplateQueue = "blocks_os_email_template_listener";

        /// <summary>
        /// The os worker part's transfer jobs (story #258): mail templates and notification configurations import and
        /// export. The worker is the only host that binds it (see <see cref="WithDataTransferQueue"/>).
        /// </summary>
        public const string DataTransferQueue = "blocks_os_data_transfer_listener";

        public const string OnlyRootTenantCanManageBuiltInNotificationConfiguration = "Only_Root_Tenant_Can_Manage_Built_In_Notification_Configuration";
        public const string BuiltInNotificationConfigurationIsReadOnly = "Built_In_Notification_Configuration_Is_Read_Only";
        public const string NotificationConfigurationPropagationNotQueued = "Notification_Configuration_Propagation_Not_Queued";

        // Receivers, channels and push message of a notification configuration. Each key has a message in the client's
        // NOTIFICATION_CONFIG_ERROR_MESSAGES map.
        public const string OnlyRootTenantCanSetDefaultAudience = "Only_Root_Tenant_Can_Set_Default_Audience";
        public const string NotificationAudienceIsLocked = "Notification_Audience_Is_Locked";
        public const string NotificationAudienceNotAllowed = "Notification_Audience_Not_Allowed";
        public const string NotificationGrantScopeUnavailable = "Notification_Grant_Scope_Unavailable";
        public const string NotificationSendToInvalid = "Notification_Send_To_Invalid";
        public const string NotificationAudienceInvalid = "Notification_Audience_Invalid";
        public const string NotificationAudienceListTooLong = "Notification_Audience_List_Too_Long";
        public const string NotificationAudienceItemTooLong = "Notification_Audience_Item_Too_Long";
        public const string NotificationFilterContextRequired = "Notification_Filter_Context_Required";
        public const string NotificationChannelRequired = "Notification_Channel_Required";
        public const string NotificationPushKeysRequired = "Notification_Push_Keys_Required";
        public const string NotificationRateLimitOutOfRange = "Notification_Rate_Limit_Out_Of_Range";
        public const string NotificationPushPlatformRequired = "Notification_Push_Platform_Required";
        public const string NotificationPushPlatformInvalid = "Notification_Push_Platform_Invalid";
        public const string NotificationPushOptionInvalid = "Notification_Push_Option_Invalid";
        public const string NotificationPushLinkInvalid = "Notification_Push_Link_Invalid";
        public const string NotificationPushExpiryOutOfRange = "Notification_Push_Expiry_Out_Of_Range";
        public const string NotificationPushColorInvalid = "Notification_Push_Color_Invalid";
        public const string NotificationPushBadgeOutOfRange = "Notification_Push_Badge_Out_Of_Range";
        public const string NotificationPushOptionsNotStored = "Notification_Push_Options_Not_Stored";

        /// <summary>Adds the notification-config queue to a worker's message configuration (Rabbit or Azure).</summary>
        public static MessageConfiguration WithNotificationConfigurationQueue(MessageConfiguration configuration)
        {
            if (configuration.RabbitMqConfiguration is { } rabbit &&
                !rabbit.ConsumerSubscriptions.Any(s => s.QueueName == NotificationConfigurationQueue))
            {
                rabbit.ConsumerSubscriptions.Add(ConsumerSubscription.BindToQueue(NotificationConfigurationQueue));
            }

            if (configuration.AzureServiceBusConfiguration is { } azure &&
                !azure.Queues.Contains(NotificationConfigurationQueue))
            {
                azure.Queues = [.. azure.Queues, NotificationConfigurationQueue];
            }

            return configuration;
        }
        /// <summary>Adds the transfer job queue (story #258) to a worker's message configuration (Rabbit or Azure).</summary>
        public static MessageConfiguration WithDataTransferQueue(MessageConfiguration configuration)
        {
            if (configuration.RabbitMqConfiguration is { } rabbit &&
                !rabbit.ConsumerSubscriptions.Any(s => s.QueueName == DataTransferQueue))
            {
                rabbit.ConsumerSubscriptions.Add(ConsumerSubscription.BindToQueue(DataTransferQueue));
            }

            if (configuration.AzureServiceBusConfiguration is { } azure &&
                !azure.Queues.Contains(DataTransferQueue))
            {
                azure.Queues = [.. azure.Queues, DataTransferQueue];
            }

            return configuration;
        }

        /// <summary>Adds the email-template queue (organization copy jobs) to a worker's message configuration (Rabbit or Azure).</summary>
        public static MessageConfiguration WithEmailTemplateQueue(MessageConfiguration configuration)
        {
            if (configuration.RabbitMqConfiguration is { } rabbit &&
                !rabbit.ConsumerSubscriptions.Any(s => s.QueueName == EmailTemplateQueue))
            {
                rabbit.ConsumerSubscriptions.Add(ConsumerSubscription.BindToQueue(EmailTemplateQueue));
            }

            if (configuration.AzureServiceBusConfiguration is { } azure &&
                !azure.Queues.Contains(EmailTemplateQueue))
            {
                azure.Queues = [.. azure.Queues, EmailTemplateQueue];
            }

            return configuration;
        }

        /// <summary>
        /// Binds the webhook queues in blocks-os-worker only: Genesis's <see cref="Blocks.Genesis.ActionConstants.WebhookQueue"/>
        /// (actions with the webhook target on) and the worker's own delivery job queue. The API only sends to the latter.
        /// </summary>
        public static MessageConfiguration WithWebhookQueues(MessageConfiguration configuration)
        {
            ArgumentNullException.ThrowIfNull(configuration);
            string[] queues = [Blocks.Genesis.ActionConstants.WebhookQueue, Webhooks.WebhookJobQueue.QueueName];
            foreach (var queue in queues)
            {
                if (configuration.RabbitMqConfiguration is { } rabbit &&
                    !rabbit.ConsumerSubscriptions.Any(s => s.QueueName == queue))
                {
                    rabbit.ConsumerSubscriptions.Add(ConsumerSubscription.BindToQueue(queue));
                }

                if (configuration.AzureServiceBusConfiguration is { } azure && !azure.Queues.Contains(queue))
                {
                    azure.Queues = [.. azure.Queues, queue];
                }
            }

            return configuration;
        }

        private const string DefaultProvider = "azure";
        private const string RabbitMqProvider = "rabbitmq";
    }
}

