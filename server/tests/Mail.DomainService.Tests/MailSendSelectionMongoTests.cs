using Blocks.Genesis;
using FluentAssertions;
using FluentValidation;
using Mail.DomainService.Entities;
using Mail.DomainService.Mails;
using Mail.DomainService.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using Moq;
using EmailTemplate = Blocks.Genesis.Entities.Os.EmailTemplate;

namespace Mail.DomainService.Tests
{
    /// <summary>
    /// SPEC10 (logic#406): which template and configuration a send uses, against a real MongoDB holding the
    /// §7 data set. Documents are inserted as raw BSON so a template without <c>OrganizationId</c> (H9) and a
    /// configuration without <c>IsOrganizationDefault</c> (C11) are stored exactly as old documents are.
    /// Every test also counts the template and configuration reads (H10: at most 2 per mapped mail).
    /// Needs a local MongoDB: <c>BLOCKS_FUNCTIONS_TEST_MONGO</c> (default <c>mongodb://localhost:27017</c>), as
    /// the other repository tests; each run uses, and drops, its own database.
    /// </summary>
    public sealed class MailSendSelectionMongoTests : IDisposable
    {
        private const string Purpose = "OrderConfirmation";
        private const string Language = "en-US";
        private const string Recipient = "user@app.test";
        private const string TemplateMissingMessage = "The purpose and language combination does not exist. Please check the EmailTemplates collection";
        private const string ConfigurationMissingMessage = "The purpose and language combination does not have a registered email server configuration. Please check the MailServerConfiguration collection";

        private readonly MongoClient _client;
        private readonly string _databaseName = "blocks_mail_select_" + Guid.NewGuid().ToString("N");
        private readonly IMongoDatabase _database;
        private readonly Mock<ISendMailService> _sender = new();
        private readonly RecordingLogger _logger = new();
        private readonly MailService _service;
        private int _selectionReads;
        private MailToBeSent? _sent;

        public MailSendSelectionMongoTests()
        {
            var url = Environment.GetEnvironmentVariable("BLOCKS_FUNCTIONS_TEST_MONGO") ?? Blocks.TestSupport.MongoIntegrationFixture.ConnectionString;
            var settings = MongoClientSettings.FromConnectionString(url);
            settings.ClusterConfigurator = cluster => cluster.Subscribe<CommandStartedEvent>(CountSelectionRead);
            _client = new MongoClient(settings);
            _database = _client.GetDatabase(_databaseName);

            var provider = new Mock<IDbContextProvider>();
            provider.Setup(p => p.GetCollection<EmailTemplate>("EmailTemplates")).Returns(_database.GetCollection<EmailTemplate>("EmailTemplates"));
            provider.Setup(p => p.GetCollection<MailServerConfiguration>("MailServerConfigurations"))
                .Returns(_database.GetCollection<MailServerConfiguration>("MailServerConfigurations"));
            provider.Setup(p => p.GetCollection<BsonDocument>("Users")).Returns(_database.GetCollection<BsonDocument>("Users"));
            provider.Setup(p => p.GetCollection<BsonDocument>("IdentityConfigurations"))
                .Returns(_database.GetCollection<BsonDocument>("IdentityConfigurations"));
            provider.Setup(p => p.GetCollection<BsonDocument>("Organizations")).Returns(_database.GetCollection<BsonDocument>("Organizations"));
            var repository = new MailRepository(provider.Object, new Blocks.TestSupport.PassThroughBlocksDataAccess());

            var validator = new EmailValidator(new CommonEmailValidator(repository),
                Options.Create(new MailAttachmentOptions { ValidateAttachmentsExist = false }));
            _sender.Setup(s => s.ProcessSendMailAsync(It.IsAny<MailToBeSent>()))
                .Callback<MailToBeSent>(m => _sent = m)
                .ReturnsAsync(MailSendResult.Success());
            _service = new MailService(validator, Mock.Of<IMessageClient>(), repository, _sender.Object, _logger);

            Users().InsertOne(new BsonDocument { { "_id", "u1" }, { "Email", Recipient } });
            SeedSection7();
        }

        public void Dispose()
        {
            BlocksContext.ClearContext();
            _client.DropDatabase(_databaseName);
        }

        private void CountSelectionRead(CommandStartedEvent e)
        {
            if (e.DatabaseNamespace?.DatabaseName != _databaseName || (e.CommandName != "find" && e.CommandName != "aggregate"))
            {
                return;
            }

            var collection = e.Command.GetValue(e.CommandName, BsonNull.Value);
            if (collection.IsString && collection.AsString is "EmailTemplates" or "MailServerConfigurations")
            {
                Interlocked.Increment(ref _selectionReads);
            }
        }

        private IMongoCollection<BsonDocument> Templates() => _database.GetCollection<BsonDocument>("EmailTemplates");
        private IMongoCollection<BsonDocument> Configurations() => _database.GetCollection<BsonDocument>("MailServerConfigurations");
        private IMongoCollection<BsonDocument> Users() => _database.GetCollection<BsonDocument>("Users");
        private IMongoCollection<BsonDocument> IdentityConfigurations() => _database.GetCollection<BsonDocument>("IdentityConfigurations");

        /// <summary>An organization as IAM stores it; <paramref name="isDisabled"/> null leaves the flag out.</summary>
        private void AddOrganization(string id, bool? isDisabled = false)
        {
            var doc = new BsonDocument { { "_id", id }, { "Name", id } };
            if (isDisabled is not null) doc.Add("IsDisabled", isDisabled.Value);
            _database.GetCollection<BsonDocument>("Organizations").InsertOne(doc);
        }

        /// <summary>The IAM settings document, as IAM writes it; <paramref name="defaultLanguage"/> null leaves the field out.</summary>
        private void SetProjectDefaultLanguage(string? defaultLanguage)
        {
            var doc = new BsonDocument { { "_id", ObjectId.GenerateNewId() }, { "IsOidcEnabled", true } };
            if (defaultLanguage is not null) doc.Add("DefaultLanguage", defaultLanguage);
            IdentityConfigurations().InsertOne(doc);
        }

        /// <summary>A template document; <paramref name="organizationId"/> null leaves the element out.</summary>
        private static BsonDocument Template(string id, string? organizationId, string? configurationId, string name = Purpose, string language = Language)
        {
            var doc = new BsonDocument
            {
                { "_id", id }, { "Name", name }, { "Language", language }, { "MailConfigurationId", configurationId ?? "" },
                { "TemplateBody", $"<p>{id}</p>" }, { "TemplateSubject", $"Subject {id}" }
            };
            if (organizationId is not null) doc.Add("OrganizationId", organizationId);
            return doc;
        }

        /// <summary>A configuration document; optional elements are left out when null, like documents written before them.</summary>
        private static BsonDocument Configuration(string id, string? organizationId, bool? isDefault = null, bool? isOrganizationDefault = null, bool? isInbound = null, bool? isProjectFallback = null)
        {
            var doc = new BsonDocument { { "_id", id }, { "Name", id }, { "Host", "smtp.test" }, { "Port", 587 }, { "SenderAddress", "noreply@app.test" } };
            if (organizationId is not null) doc.Add("OrganizationId", organizationId);
            if (isDefault is not null) doc.Add("IsDefault", isDefault.Value);
            if (isOrganizationDefault is not null) doc.Add("IsOrganizationDefault", isOrganizationDefault.Value);
            if (isInbound is not null) doc.Add("IsInbound", isInbound.Value);
            if (isProjectFallback is not null) doc.Add("IsProjectFallback", isProjectFallback.Value);
            return doc;
        }

        // §7: T1 OrderConfirmation/en-US/default (C-def), T2 the same in acme (no configuration);
        // C-def project default, C-acme acme's organization default, C-in acme inbound.
        private void SeedSection7()
        {
            Templates().InsertMany([Template("T1", "default", "C-def"), Template("T2", "acme", "")]);
            Configurations().InsertMany([
                Configuration("C-def", "default", isDefault: true),
                Configuration("C-acme", "acme", isOrganizationDefault: true),
                Configuration("C-in", "acme", isInbound: true)
            ]);
        }

        private static void SignIn(string? organizationId) =>
            BlocksContext.SetContext(BlocksContext.Create("t1", [], "caller", true, "/api/mail", organizationId, DateTime.UtcNow.AddMinutes(5),
                Recipient, [], "caller", "", "Caller", "token", "t1"));

        private static SendMail Send(string purpose = Purpose, string language = Language) =>
            new() { Purpose = purpose, Language = language, To = [Recipient] };

        private async Task<BaseMutationResponse> HttpSend(string? tokenOrganization, string purpose = Purpose, string language = Language)
        {
            SignIn(tokenOrganization);
            _selectionReads = 0;
            _sent = null;
            return await _service.ProcessMailAsync(Send(purpose, language));
        }

        private void ExpectSent(string templateId, string configurationId)
        {
            _sent.Should().NotBeNull();
            _sent!.EmailTemplate.ItemId.Should().Be(templateId);
            _sent.MailServerConfiguration.ItemId.Should().Be(configurationId);
            _selectionReads.Should().BeLessThanOrEqualTo(2, "H10: one read chooses the template, one the configuration");
        }

        [Fact]
        public async Task Example1_H1_H5_TokenOrganizationTemplate_UsesTheOrganizationDefaultConfiguration()
        {
            var response = await HttpSend("acme");

            response.IsSuccess.Should().BeTrue();
            ExpectSent("T2", "C-acme");
            _selectionReads.Should().Be(2);
        }

        [Fact]
        public async Task Example2_H2_H4_OrganizationWithoutTemplate_UsesTheDefaultTemplateAndItsConfiguration()
        {
            (await HttpSend("globex")).IsSuccess.Should().BeTrue();

            ExpectSent("T1", "C-def");
        }

        [Fact]
        public async Task Example3_H3_QueueSendWithoutAnOrganization_UsesTheDefaultOrganization_WhateverTheContextSays()
        {
            SignIn("acme");
            _selectionReads = 0;

            (await _service.ProcessQueuedMailAsync(Send())).IsSuccess.Should().BeTrue();

            ExpectSent("T1", "C-def");
        }

        [Fact]
        public async Task QueueSend_NamingAnOrganization_UsesThatOrganizationsTemplateAndConfiguration()
        {
            SignIn("globex");
            _selectionReads = 0;
            var message = Send();
            message.OrganizationId = "acme";

            (await _service.ProcessQueuedMailAsync(message)).IsSuccess.Should().BeTrue();

            ExpectSent("T2", "C-acme");
            _logger.Lines.Should().Contain(l => l.Message.Contains(" organizationId=acme ") && l.Message.Contains("templateOrganizationId=acme"));
        }

        [Fact]
        public async Task QueueSend_NamingAnOrganizationWithoutTheTemplate_FallsBackToTheDefaultTemplate()
        {
            SignIn("acme");
            _selectionReads = 0;
            var message = Send();
            message.OrganizationId = "globex";

            (await _service.ProcessQueuedMailAsync(message)).IsSuccess.Should().BeTrue();

            ExpectSent("T1", "C-def");
        }

        [Theory]
        [InlineData("default")]
        [InlineData("")]
        [InlineData("  ")]
        public async Task QueueSend_NamingTheDefaultOrBlankOrganization_UsesTheDefaultOrganization(string organizationId)
        {
            SignIn("acme");
            _selectionReads = 0;
            var message = Send();
            message.OrganizationId = organizationId;

            (await _service.ProcessQueuedMailAsync(message)).IsSuccess.Should().BeTrue();

            ExpectSent("T1", "C-def");
        }

        private async Task<BaseMutationResponse> HttpSendNaming(string? tokenOrganization, string? organizationId, string language = Language)
        {
            SignIn(tokenOrganization);
            _selectionReads = 0;
            _sent = null;
            var message = Send(language: language);
            message.OrganizationId = organizationId;
            return await _service.ProcessMailAsync(message);
        }

        private bool LoggedOrganizationIgnored() =>
            _logger.Lines.Any(l => l.Level == LogLevel.Warning && l.Message.StartsWith("MAIL ORGANIZATION IGNORED"));

        [Theory]
        [InlineData("default", false)]
        [InlineData("default", null)] // stored without the IsDisabled flag
        [InlineData("", false)]
        [InlineData(null, false)]
        public async Task HttpSend_ByADefaultCaller_UsesTheNamedOrganizationsTemplateAndConfiguration(string? tokenOrganization, bool? isDisabled)
        {
            AddOrganization("acme", isDisabled);

            (await HttpSendNaming(tokenOrganization, "acme")).IsSuccess.Should().BeTrue();

            ExpectSent("T2", "C-acme");
            LoggedOrganizationIgnored().Should().BeFalse();
        }

        [Fact]
        public async Task HttpSend_ByADefaultCaller_NamingAnOrganizationWithoutTheTemplate_FallsBackToTheDefaultTemplate()
        {
            AddOrganization("globex");

            (await HttpSendNaming("default", "globex")).IsSuccess.Should().BeTrue();

            ExpectSent("T1", "C-def");
            LoggedOrganizationIgnored().Should().BeFalse();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        [InlineData("default")]
        public async Task HttpSend_ByADefaultCaller_NamingNoneOrTheDefault_UsesTheDefaultOrganization(string? organizationId)
        {
            AddOrganization("acme");

            (await HttpSendNaming("default", organizationId)).IsSuccess.Should().BeTrue();

            ExpectSent("T1", "C-def");
            LoggedOrganizationIgnored().Should().BeFalse();
        }

        [Theory]
        [InlineData(false)] // acme has templates but no organization record
        [InlineData(true)]
        public async Task HttpSend_ByADefaultCaller_NamingAnUnknownOrDisabledOrganization_StillSendsTheDefaultTemplate(bool storedDisabled)
        {
            if (storedDisabled) AddOrganization("acme", isDisabled: true);

            (await HttpSendNaming("default", "acme")).IsSuccess.Should().BeTrue();

            ExpectSent("T1", "C-def");
            LoggedOrganizationIgnored().Should().BeTrue();
        }

        [Fact]
        public async Task HttpSend_AnIgnoredOrganizationWithLineBreaks_CannotForgeALogEntry()
        {
            (await HttpSendNaming("default", "acme\r\nMAIL PERSISTED: forged")).IsSuccess.Should().BeTrue();

            LoggedOrganizationIgnored().Should().BeTrue();
            _logger.Lines.Should().NotContain(l => l.Message.Contains('\n') || l.Message.Contains('\r'));
        }

        [Theory]
        [InlineData("globex", "acme", "T1", "C-def")] // globex has no template of its own, and never gets acme's
        [InlineData("acme", "globex", "T2", "C-acme")]
        [InlineData("acme", "default", "T2", "C-acme")]
        public async Task HttpSend_ByACallerOfAnotherOrganization_IgnoresTheNamedOne(string token, string named, string template, string configuration)
        {
            AddOrganization("acme");
            AddOrganization("globex");

            (await HttpSendNaming(token, named)).IsSuccess.Should().BeTrue();

            ExpectSent(template, configuration);
        }

        [Fact]
        public async Task Example4_C1_InboundTemplateConfiguration_IsSkippedForTheOrganizationDefault()
        {
            Templates().UpdateOne(Builders<BsonDocument>.Filter.Eq("_id", "T2"), Builders<BsonDocument>.Update.Set("MailConfigurationId", "C-in"));

            (await HttpSend("acme")).IsSuccess.Should().BeTrue();

            ExpectSent("T2", "C-acme");
        }

        [Fact]
        public async Task Example5_H7_TestMailByTemplateId_SendsThatTemplate_WithItsOrganizationForTheConfiguration()
        {
            SignIn("default");
            _selectionReads = 0;

            var response = await _service.ProcessMailToAnyAsync(new SendMailToAny
            {
                IsTestMail = true, TemplateId = "T2", Purpose = "SomethingElse", Language = "zz-ZZ", To = [Recipient]
            });

            response.IsSuccess.Should().BeTrue();
            ExpectSent("T2", "C-acme");
            _sent!.Name.Should().Be(Purpose, "6.5: Purpose and Language come from the template");
            _sent.Language.Should().Be(Language);
        }

        [Fact]
        public async Task Example6_NoTemplateForTheLanguage_NoProjectDefault_FallsBackToEnUs()
        {
            var response = await HttpSend("acme", language: "zz-ZZ");

            response.IsSuccess.Should().BeTrue();
            _sent!.EmailTemplate.ItemId.Should().Be("T2");
            _sent.Language.Should().Be("en-US");
            _sent.MailServerConfiguration.ItemId.Should().Be("C-acme");
            _selectionReads.Should().Be(3, "zz-ZZ, then en-US, then the configuration");
            _logger.Lines.Should().ContainSingle(l => l.Message.StartsWith("MAIL LANGUAGE FALLBACK:"))
                .Which.Message.Should().Contain("no OrderConfirmation template in zz-ZZ; using the fallback language en-US");
            _logger.Lines.Should().Contain(l => l.Message.StartsWith("MAIL MAPPING") && l.Message.Contains("languageSource=fallback"));
        }

        [Fact]
        public async Task C5_NoTemplateInTheRequestedTheProjectDefaultOrTheFallbackLanguage_Returns400WithTheTemplateMessage()
        {
            SetProjectDefaultLanguage("de-CH");
            Templates().InsertOne(Template("T6", "default", "C-def", name: "Contract", language: "fr-FR"));

            var response = await HttpSend("acme", purpose: "Contract", language: "en-CH");

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("Name").WhoseValue.Should().Be(TemplateMissingMessage);
            _sender.Verify(s => s.ProcessSendMailAsync(It.IsAny<MailToBeSent>()), Times.Never);
            _selectionReads.Should().Be(3, "en-CH, de-CH and en-US were looked up; no template, so no configuration read");
            _logger.Lines.Should().Contain(l => l.Message.StartsWith("MAIL MAPPING: no EmailTemplate") && l.Message.Contains("languageSource=none"));
            _logger.Lines.Should().ContainSingle(l => l.Message.StartsWith("MAIL REJECTED (validation):"))
                .Which.Message.Should().Contain("language=en-CH");
        }

        [Fact]
        public async Task SignatureCase_EnChWithoutTemplate_UsesTheProjectDefaultLanguage()
        {
            SetProjectDefaultLanguage("de-CH");
            Templates().InsertMany([
                Template("T6-de", "default", "C-def", name: "EsignatureLoginLink", language: "de-CH"),
                Template("T6-en", "default", "C-def", name: "EsignatureLoginLink", language: "en-US")
            ]);

            var response = await HttpSend(null, purpose: "EsignatureLoginLink", language: "en-CH");

            response.IsSuccess.Should().BeTrue();
            ExpectSentAfterFallback("T6-de", "de-CH");
            _logger.Lines.Should().Contain(l => l.Message.StartsWith("MAIL MAPPING") && l.Message.Contains("languageSource=project-default"));
        }

        [Fact]
        public async Task ProjectDefaultWithoutTemplate_FallsBackToEnUs()
        {
            SetProjectDefaultLanguage("de-CH");
            Templates().InsertOne(Template("T6-en", "default", "C-def", name: "EsignatureLoginLink", language: "en-US"));

            (await HttpSend(null, purpose: "EsignatureLoginLink", language: "en-CH")).IsSuccess.Should().BeTrue();

            ExpectSentAfterFallback("T6-en", "en-US");
        }

        [Fact]
        public async Task RequestedLanguageWithTemplate_IsUsed_AndTheProjectDefaultIsNeverRead()
        {
            SetProjectDefaultLanguage("de-CH");
            Templates().InsertOne(Template("T6-de", "default", "C-def", language: "de-CH"));

            (await HttpSend(null)).IsSuccess.Should().BeTrue();

            ExpectSent("T1", "C-def");
            _sent!.Language.Should().Be("en-US");
            _logger.Lines.Should().NotContain(l => l.Message.StartsWith("MAIL LANGUAGE FALLBACK"));
            _logger.Lines.Should().Contain(l => l.Message.StartsWith("MAIL MAPPING") && l.Message.Contains("languageSource=requested"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public async Task BlankLanguage_GoesStraightToTheProjectDefault(string blank)
        {
            SetProjectDefaultLanguage("de-CH");
            Templates().InsertOne(Template("T6-de", "default", "C-def", language: "de-CH"));

            (await HttpSend(null, language: blank)).IsSuccess.Should().BeTrue();

            ExpectSent("T6-de", "C-def");
            _sent!.Language.Should().Be("de-CH");
        }

        [Fact]
        public async Task ProjectDefaultEqualToTheFallback_IsLookedUpOnce()
        {
            SetProjectDefaultLanguage("en-US");

            (await HttpSend("acme", language: "zz-ZZ")).IsSuccess.Should().BeTrue();

            _selectionReads.Should().Be(3, "zz-ZZ, en-US once, then the configuration");
        }

        private void ExpectSentAfterFallback(string templateId, string language)
        {
            _sent.Should().NotBeNull();
            _sent!.EmailTemplate.ItemId.Should().Be(templateId);
            _sent.Language.Should().Be(language);
            _sent.MailServerConfiguration.ItemId.Should().Be("C-def");
        }

        [Fact]
        public async Task Example7_H9_TemplateWithoutOrganizationId_IsADefaultTemplate()
        {
            Templates().InsertOne(Template("T3", organizationId: null, configurationId: "C-def", name: "Welcome"));

            (await HttpSend("acme", purpose: "Welcome")).IsSuccess.Should().BeTrue();

            ExpectSent("T3", "C-def");
        }

        [Theory]
        [InlineData("")]
        [InlineData(null)]
        public async Task EmptyTemplateOrganizationId_IsADefaultTemplate(string? stored)
        {
            var doc = Template("T3", organizationId: null, configurationId: "C-def", name: "Welcome");
            doc.Add("OrganizationId", stored is null ? BsonNull.Value : stored);
            Templates().InsertOne(doc);

            (await HttpSend("acme", purpose: "Welcome")).IsSuccess.Should().BeTrue();

            ExpectSent("T3", "C-def");
        }

        [Theory]
        [InlineData("default")]
        [InlineData("")]
        [InlineData("  ")]
        [InlineData(null)]
        public async Task H5_C6_DefaultOrganization_UsesItsOrganizationDefaultConfiguration_StoredWithoutOrganizationId(string? tokenOrganization)
        {
            Templates().InsertOne(Template("T4", "default", "", name: "Invoice"));
            Configurations().InsertOne(Configuration("C-org-def", organizationId: null, isOrganizationDefault: true));

            (await HttpSend(tokenOrganization, purpose: "Invoice")).IsSuccess.Should().BeTrue();

            ExpectSent("T4", "C-org-def");
            _logger.Lines.Should().Contain(l => l.Message.Contains(" organizationId=default ") && l.Message.Contains("configurationSource=organization-default"));
        }

        [Fact]
        public async Task H5_AProjectDefaultThatIsAnotherOrganizationsDefault_IsUsedAsTheProjectDefault()
        {
            // C-0 sorts first and is both the project default and acme's organization default; for globex it can
            // only be the project default.
            Templates().InsertOne(Template("T4", "default", "", name: "Invoice"));
            Configurations().InsertOne(Configuration("C-0", "acme", isDefault: true, isOrganizationDefault: true));

            (await HttpSend("globex", purpose: "Invoice")).IsSuccess.Should().BeTrue();

            ExpectSent("T4", "C-0");
            _logger.Lines.Should().Contain(l => l.Message.StartsWith("MAIL MAPPING") && l.Message.Contains("configurationSource=project-default"));
        }

        [Fact]
        public async Task H6_NoTemplateConfigurationAndNoOrganizationDefault_UsesTheProjectDefault()
        {
            Templates().InsertOne(Template("T4", "default", "", name: "Invoice"));

            (await HttpSend("globex", purpose: "Invoice")).IsSuccess.Should().BeTrue();

            ExpectSent("T4", "C-def");
        }

        [Fact]
        public async Task H6_AnotherOrganizationsDefault_IsNeverUsed()
        {
            Templates().InsertOne(Template("T4", "default", "", name: "Invoice"));

            (await HttpSend("default", purpose: "Invoice")).IsSuccess.Should().BeTrue();

            ExpectSent("T4", "C-def");
        }

        [Fact]
        public async Task C2_InboundOrganizationAndProjectDefaults_AreNotUsed_C4_Returns400WithTheConfigurationMessage()
        {
            Configurations().DeleteMany(FilterDefinition<BsonDocument>.Empty);
            Configurations().InsertMany([
                Configuration("C-def-in", "default", isDefault: true, isInbound: true),
                Configuration("C-acme-in", "acme", isOrganizationDefault: true, isInbound: true)
            ]);

            var response = await HttpSend("acme");

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("Name").WhoseValue.Should().Be(ConfigurationMissingMessage);
            _sender.Verify(s => s.ProcessSendMailAsync(It.IsAny<MailToBeSent>()), Times.Never);
            _selectionReads.Should().Be(2);
        }

        [Fact]
        public async Task C3_DeletedTemplateConfiguration_FallsBackToTheOrganizationDefault_ThenTheProjectDefault()
        {
            Templates().UpdateOne(Builders<BsonDocument>.Filter.Eq("_id", "T2"), Builders<BsonDocument>.Update.Set("MailConfigurationId", "C-gone"));

            (await HttpSend("acme")).IsSuccess.Should().BeTrue();
            ExpectSent("T2", "C-acme");

            Configurations().DeleteOne(Builders<BsonDocument>.Filter.Eq("_id", "C-acme"));
            (await HttpSend("acme")).IsSuccess.Should().BeTrue();
            ExpectSent("T2", "C-def");
        }

        [Fact]
        public async Task C5_OnlyAnotherOrganizationHasTheTemplate_Returns400()
        {
            Templates().InsertOne(Template("T5", "other", "C-def", name: "Private"));

            var response = await HttpSend("acme", purpose: "Private");

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("Name").WhoseValue.Should().Be(TemplateMissingMessage);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        public async Task C6_TokenWithoutOrganization_UsesTheDefaultOrganization(string? tokenOrganization)
        {
            (await HttpSend(tokenOrganization)).IsSuccess.Should().BeTrue();

            ExpectSent("T1", "C-def");
        }

        [Fact]
        public async Task C7_OrganizationFieldsInTheBody_AreIgnored()
        {
            var request = System.Text.Json.JsonSerializer.Deserialize<SendMailToAny>(
                $$"""{ "Purpose": "{{Purpose}}", "Language": "{{Language}}", "To": ["{{Recipient}}"], "OrganizationId": "acme", "organizationIds": ["acme"] }""")!;
            SignIn("globex");
            _selectionReads = 0;

            (await _service.ProcessMailToAnyAsync(request)).IsSuccess.Should().BeTrue();

            ExpectSent("T1", "C-def");
        }

        [Fact]
        public async Task C8_TemplateIdWithoutTestMail_IsIgnored()
        {
            SignIn("acme");
            _selectionReads = 0;

            (await _service.ProcessMailToAnyAsync(new SendMailToAny { TemplateId = "T1", Purpose = Purpose, Language = Language, To = [Recipient] }))
                .IsSuccess.Should().BeTrue();

            ExpectSent("T2", "C-acme");
        }

        [Fact]
        public async Task C9_UnknownTemplateId_Returns400WithTheTemplateMessage()
        {
            SignIn("default");
            _selectionReads = 0;

            var response = await _service.ProcessMailToAnyAsync(new SendMailToAny
            {
                IsTestMail = true, TemplateId = "no-such-template", Purpose = Purpose, Language = Language, To = [Recipient]
            });

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("Name").WhoseValue.Should().Be(TemplateMissingMessage);
            _selectionReads.Should().Be(1, "no template, so no configuration read");
        }

        [Fact]
        public async Task C9_UnknownTemplateId_WithoutPurpose_StillReportsTheTemplateMessage()
        {
            SignIn("default");

            var response = await _service.ProcessMailToAnyAsync(new SendMailToAny
            {
                IsTestMail = true, TemplateId = "no-such-template", Language = Language, To = [Recipient]
            });

            response.Errors.Should().ContainKey("Name").WhoseValue.Should().Be(TemplateMissingMessage);
        }

        [Fact]
        public async Task H1_OrganizationIdStartingWithDollar_IsMatchedLiterally()
        {
            Templates().InsertOne(Template("T7", "$acme", ""));

            (await HttpSend("$acme")).IsSuccess.Should().BeTrue();

            _sent!.EmailTemplate.ItemId.Should().Be("T7");
        }

        [Fact]
        public async Task C10_DuplicateTemplatesInTheOrganization_PickTheLowestItemId_AndWarnWithBothIds()
        {
            Templates().InsertOne(Template("T0-acme-dup", "acme", ""));

            (await HttpSend("acme")).IsSuccess.Should().BeTrue();

            ExpectSent("T0-acme-dup", "C-acme");
            _logger.Lines.Should().Contain(l => l.Level == LogLevel.Warning && l.Message.Contains("T0-acme-dup") && l.Message.Contains("T2"));
        }

        [Fact]
        public async Task C10_ManyLowerDefaultDuplicates_NeverHideTheOrganizationsOwnTemplate()
        {
            Templates().InsertMany([Template("A1", "default", "C-def"), Template("A2", "default", "C-def"), Template("A3", null, "C-def")]);

            (await HttpSend("acme")).IsSuccess.Should().BeTrue();

            ExpectSent("T2", "C-acme");
            _logger.Lines.Should().NotContain(l => l.Level == LogLevel.Warning && l.Message.Contains("T2"));
        }

        [Fact]
        public async Task C10_DuplicatesInTheDefaultOrganization_IncludingMissingOrganizationId_PickTheLowestItemId()
        {
            Templates().InsertOne(Template("T0-default-dup", organizationId: null, configurationId: "C-def"));

            (await HttpSend("globex")).IsSuccess.Should().BeTrue();

            ExpectSent("T0-default-dup", "C-def");
            _logger.Lines.Should().Contain(l => l.Level == LogLevel.Warning && l.Message.Contains("T0-default-dup") && l.Message.Contains("T1"));
        }

        [Fact]
        public async Task H8_SingleOrganizationProject_ChoosesTheSameTemplateAndConfigurationAsBefore()
        {
            // Everything in the Default organization: the template and the configuration it names, as before.
            Templates().DeleteOne(Builders<BsonDocument>.Filter.Eq("_id", "T2"));
            Configurations().DeleteMany(Builders<BsonDocument>.Filter.Eq("OrganizationId", "acme"));
            Configurations().InsertOne(Configuration("C-other", organizationId: null));
            Templates().InsertOne(Template("T6", organizationId: null, configurationId: "C-other", name: "Reset"));

            foreach (var token in new[] { "default", "", "acme" })
            {
                (await HttpSend(token)).IsSuccess.Should().BeTrue();
                ExpectSent("T1", "C-def");
                (await HttpSend(token, purpose: "Reset")).IsSuccess.Should().BeTrue();
                ExpectSent("T6", "C-other");
            }
        }

        [Fact]
        public async Task H11_MappingLogsTheOrganizationAndTheConfigurationStep()
        {
            await HttpSend("acme");

            _logger.Lines.Should().Contain(l => l.Message.StartsWith("MAIL MAPPING")
                && l.Message.Contains("organizationId=acme")
                && l.Message.Contains("templateOrganizationId=acme")
                && l.Message.Contains("configurationSource=organization-default"));
            _logger.Lines.Should().NotContain(l => l.Message.StartsWith("MAIL MAPPING") && l.Message.Contains(Recipient));
        }

        [Fact]
        public async Task H11_MappingLines_CarryIdsAndOrganizationsOnly_NoRequestValueOrAddress()
        {
            SignIn("acme");
            await _service.ProcessMailAsync(new SendMail
            {
                Purpose = Purpose, Language = Language, To = [Recipient], Cc = [Recipient], CorrelationId = "corr-406"
            });
            Templates().InsertOne(Template("T0-acme-dup", "acme", ""));
            await _service.ProcessMailAsync(Send());
            Configurations().DeleteMany(FilterDefinition<BsonDocument>.Empty);
            await _service.ProcessMailAsync(Send());
            await _service.ProcessMailAsync(Send(language: "zz-ZZ"));

            var mapping = _logger.Lines.Where(l => l.Message.StartsWith("MAIL MAPPING")).ToList();
            mapping.Select(l => l.Level).Should().Contain([LogLevel.Information, LogLevel.Warning, LogLevel.Error]);
            mapping.Should().OnlyContain(l => l.Message.Contains("organizationId=acme"));
            foreach (var value in new[] { Recipient, "@app.test", Purpose, Language, "zz-ZZ", "corr-406" })
            {
                mapping.Should().NotContain(l => l.Message.Contains(value), $"no request value ({value}) belongs in a MAIL MAPPING line");
            }
        }

        [Fact]
        public async Task H11_ATokenOrganizationWithLineBreaks_CannotForgeALogEntry()
        {
            await HttpSend("acme\r\nMAIL PERSISTED: forged");

            var mapping = _logger.Lines.Where(l => l.Message.StartsWith("MAIL MAPPING")).ToList();
            mapping.Should().NotBeEmpty();
            mapping.Should().OnlyContain(l => !l.Message.Contains('\r') && !l.Message.Contains('\n'));
            _logger.Lines.Should().NotContain(l => l.Message.StartsWith("MAIL PERSISTED: forged"));
        }

        [Fact]
        public async Task H11_MissingConfigurationIsLoggedWithSourceNone()
        {
            Configurations().DeleteMany(FilterDefinition<BsonDocument>.Empty);

            await HttpSend("acme");

            _logger.Lines.Should().Contain(l => l.Level == LogLevel.Error && l.Message.StartsWith("MAIL MAPPING")
                && l.Message.Contains("organizationId=acme") && l.Message.Contains("configurationSource=none"));
        }

        // ---------- blocks-os-net-react#225: the project default (IsProjectFallback) ----------

        /// <summary>Example 2: "Welcome" of the Default organization names no configuration; g1 is the project default.</summary>
        private void SeedProjectFallback(string fallbackOrganization = "default")
        {
            Templates().InsertOne(Template("T-welcome", "default", "", name: "Welcome"));
            Configurations().InsertOne(Configuration("g1", fallbackOrganization, isProjectFallback: true));
        }

        private void ExpectSource(string source) =>
            _logger.Lines.Should().Contain(l => l.Message.StartsWith("MAIL MAPPING") && l.Message.Contains($"configurationSource={source}"));

        [Fact]
        public async Task ProjectFallback_H6_OrganizationWithoutADefault_UsesTheProjectDefault()
        {
            SeedProjectFallback();

            (await HttpSend("globex", purpose: "Welcome")).IsSuccess.Should().BeTrue();

            ExpectSent("T-welcome", "g1");
            _selectionReads.Should().Be(2, "C12: the project default joins the one configuration read");
            ExpectSource("project-fallback");
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public async Task ProjectFallback_H6_C15_StoredWithoutAnOrganization_IsADefaultOrganizationConfiguration(string? organizationId)
        {
            Templates().InsertOne(Template("T-welcome", "default", "", name: "Welcome"));
            var doc = Configuration("g1", organizationId: null, isProjectFallback: true);
            if (organizationId is not null) doc.Add("OrganizationId", organizationId);
            Configurations().InsertOne(doc);

            (await HttpSend("globex", purpose: "Welcome")).IsSuccess.Should().BeTrue();

            ExpectSent("T-welcome", "g1");
            ExpectSource("project-fallback");
        }

        [Fact]
        public async Task ProjectFallback_H6_QueuedMailWithoutAnOrganization_UsesTheProjectDefault()
        {
            // IAM invites and password resets: the Default organization, which has no default of its own here.
            SeedProjectFallback();
            SignIn("acme");
            _selectionReads = 0;

            (await _service.ProcessQueuedMailAsync(Send(purpose: "Welcome"))).IsSuccess.Should().BeTrue();

            ExpectSent("T-welcome", "g1");
            ExpectSource("project-fallback");
        }

        [Fact]
        public async Task ProjectFallback_H7_TheTemplatesOwnConfiguration_WinsOverTheProjectDefault()
        {
            SeedProjectFallback();
            Configurations().InsertOne(Configuration("s1", "default"));
            Templates().UpdateOne(Builders<BsonDocument>.Filter.Eq("_id", "T-welcome"), Builders<BsonDocument>.Update.Set("MailConfigurationId", "s1"));

            (await HttpSend("globex", purpose: "Welcome")).IsSuccess.Should().BeTrue();

            ExpectSent("T-welcome", "s1");
            ExpectSource("template");
        }

        [Fact]
        public async Task ProjectFallback_H8_TheOrganizationsOwnDefault_WinsOverTheProjectDefault()
        {
            SeedProjectFallback();

            (await HttpSend("acme", purpose: "Welcome")).IsSuccess.Should().BeTrue();

            ExpectSent("T-welcome", "C-acme");
            ExpectSource("organization-default");
        }

        [Fact]
        public async Task ProjectFallback_H8_TheDefaultOrganizationsOwnDefault_WinsForDefaultOrganizationSends()
        {
            SeedProjectFallback();
            Configurations().InsertOne(Configuration("C-org-def", "default", isOrganizationDefault: true));

            (await HttpSend("default", purpose: "Welcome")).IsSuccess.Should().BeTrue();

            ExpectSent("T-welcome", "C-org-def");
            ExpectSource("organization-default");
        }

        [Fact]
        public async Task ProjectFallback_H9_C10_WithoutOne_ThePlatformRecordIsUsedAsBefore()
        {
            // Example 5 after removal, and C10 after a delete: no configuration carries the mark.
            Templates().InsertOne(Template("T-welcome", "default", "", name: "Welcome"));
            Configurations().InsertOne(Configuration("g1", "default", isProjectFallback: false));

            (await HttpSend("globex", purpose: "Welcome")).IsSuccess.Should().BeTrue();

            ExpectSent("T-welcome", "C-def");
            ExpectSource("project-default");
        }

        [Fact]
        public async Task ProjectFallback_C11_ATemplateNamingADeletedConfiguration_ContinuesToTheProjectDefault()
        {
            SeedProjectFallback();
            Templates().UpdateOne(Builders<BsonDocument>.Filter.Eq("_id", "T-welcome"), Builders<BsonDocument>.Update.Set("MailConfigurationId", "gone"));

            (await HttpSend("globex", purpose: "Welcome")).IsSuccess.Should().BeTrue();

            ExpectSent("T-welcome", "g1");
            ExpectSource("project-fallback");
        }

        [Fact]
        public async Task ProjectFallback_C8_WhileTwoMarksExist_TheLowestIdWins()
        {
            SeedProjectFallback();
            Configurations().InsertOne(Configuration("g0", "default", isProjectFallback: true));

            (await HttpSend("globex", purpose: "Welcome")).IsSuccess.Should().BeTrue();

            ExpectSent("T-welcome", "g0");
        }

        [Fact]
        public async Task ProjectFallback_AnInboundMark_IsNeverUsed()
        {
            Templates().InsertOne(Template("T-welcome", "default", "", name: "Welcome"));
            Configurations().InsertOne(Configuration("g1", "default", isInbound: true, isProjectFallback: true));

            (await HttpSend("globex", purpose: "Welcome")).IsSuccess.Should().BeTrue();

            ExpectSent("T-welcome", "C-def");
            ExpectSource("project-default");
        }

        [Fact]
        public async Task ProjectFallback_AMarkOnAnotherOrganizationsConfiguration_IsNeverUsed()
        {
            // The invariant keeps the mark on Default organization configurations; one written elsewhere is ignored.
            SeedProjectFallback(fallbackOrganization: "acme");

            (await HttpSend("globex", purpose: "Welcome")).IsSuccess.Should().BeTrue();

            ExpectSent("T-welcome", "C-def");
            ExpectSource("project-default");
        }

        [Fact]
        public async Task ProjectFallback_C10_NoOutboundCandidateAtAll_StillFailsAsBefore()
        {
            Configurations().DeleteMany(FilterDefinition<BsonDocument>.Empty);
            Templates().InsertOne(Template("T-welcome", "default", "", name: "Welcome"));
            Configurations().InsertOne(Configuration("g1", "default", isInbound: true, isProjectFallback: true));

            var response = await HttpSend("globex", purpose: "Welcome");

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainValue(ConfigurationMissingMessage);
            ExpectSource("none");
        }

        // ---------- blocks-os-net-react#226: the shared organization default (DefaultForOrganizationIds) ----------

        /// <summary>Example 2 of #226: "Invoice" of the Default organization names no configuration; g2 lists the organizations.</summary>
        private void SeedShared(string id, string? organizationId, params string[] organizations)
        {
            if (Templates().CountDocuments(Builders<BsonDocument>.Filter.Eq("_id", "T-invoice")) == 0)
            {
                Templates().InsertOne(Template("T-invoice", "default", "", name: "Invoice"));
            }
            var doc = Configuration(id, organizationId);
            doc.Add("DefaultForOrganizationIds", new BsonArray(organizations));
            Configurations().InsertOne(doc);
        }

        [Fact]
        public async Task SharedDefault_H8_AnOrganizationWithoutItsOwnDefault_UsesTheSharedConfigurationListingIt()
        {
            SeedShared("g2", "default", "acme", "globex", "initech");
            Configurations().InsertOne(Configuration("g1", "default", isProjectFallback: true));

            (await HttpSend("globex", purpose: "Invoice")).IsSuccess.Should().BeTrue();

            ExpectSent("T-invoice", "g2");
            _selectionReads.Should().Be(2, "C13: the shared candidate joins the one configuration read");
            ExpectSource("organization-shared-default");
        }

        [Fact]
        public async Task SharedDefault_H8_QueuedMailNamingTheOrganization_UsesIt()
        {
            SeedShared("g2", "default", "globex");
            SignIn("default");
            _selectionReads = 0;

            (await _service.ProcessQueuedMailAsync(new SendMail { Purpose = "Invoice", Language = Language, To = [Recipient], OrganizationId = "globex" })).IsSuccess.Should().BeTrue();

            ExpectSent("T-invoice", "g2");
            ExpectSource("organization-shared-default");
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public async Task SharedDefault_H8_AConfigurationStoredWithoutAnOrganization_IsADefaultOrganizationOne(string? organizationId)
        {
            Templates().InsertOne(Template("T-invoice", "default", "", name: "Invoice"));
            var doc = Configuration("g2", organizationId: null);
            if (organizationId is not null) doc.Add("OrganizationId", organizationId);
            doc.Add("DefaultForOrganizationIds", new BsonArray { "globex" });
            Configurations().InsertOne(doc);

            (await HttpSend("globex", purpose: "Invoice")).IsSuccess.Should().BeTrue();

            ExpectSent("T-invoice", "g2");
        }

        [Fact]
        public async Task SharedDefault_H9_TheOrganizationsOwnDefault_WinsOverASharedOne()
        {
            // acme has its own default C-acme (§7 seed) and is also listed on g2.
            SeedShared("g2", "default", "acme");

            (await HttpSend("acme", purpose: "Invoice")).IsSuccess.Should().BeTrue();

            ExpectSent("T-invoice", "C-acme");
            ExpectSource("organization-default");
        }

        [Fact]
        public async Task SharedDefault_TheTemplatesOwnConfiguration_WinsOverASharedOne()
        {
            SeedShared("g2", "default", "globex");
            Configurations().InsertOne(Configuration("s1", "default"));
            Templates().UpdateOne(Builders<BsonDocument>.Filter.Eq("_id", "T-invoice"), Builders<BsonDocument>.Update.Set("MailConfigurationId", "s1"));

            (await HttpSend("globex", purpose: "Invoice")).IsSuccess.Should().BeTrue();

            ExpectSent("T-invoice", "s1");
            ExpectSource("template");
        }

        [Fact]
        public async Task SharedDefault_H10_AnOrganizationOnNoList_ContinuesToTheProjectDefault()
        {
            SeedShared("g2", "default", "acme");
            Configurations().InsertOne(Configuration("g1", "default", isProjectFallback: true));

            (await HttpSend("globex", purpose: "Invoice")).IsSuccess.Should().BeTrue();

            ExpectSent("T-invoice", "g1");
            ExpectSource("project-fallback");
        }

        [Fact]
        public async Task SharedDefault_H10_WithoutAProjectDefault_ThePlatformRecordIsUsed()
        {
            SeedShared("g2", "default", "acme");

            (await HttpSend("globex", purpose: "Invoice")).IsSuccess.Should().BeTrue();

            ExpectSent("T-invoice", "C-def");
            ExpectSource("project-default");
        }

        [Fact]
        public async Task SharedDefault_C11_WhenTwoListsHoldTheOrganization_TheLowestIdWinsAndATieIsLoggedWithIdsOnly()
        {
            SeedShared("g3", "default", "globex");
            SeedShared("g2", "default", "globex", "acme");

            (await HttpSend("globex", purpose: "Invoice")).IsSuccess.Should().BeTrue();

            ExpectSent("T-invoice", "g2");
            var warning = _logger.Lines.Should().ContainSingle(l => l.Level == LogLevel.Warning && l.Message.Contains("shared configurations")).Subject;
            warning.Message.Should().Be("MAIL MAPPING: 2 shared configurations list organization globex; using the lowest ItemId g2. configurationIds=g2,g3");
        }

        [Fact]
        public async Task SharedDefault_C18_DefaultOrganizationSends_NeverUseAList()
        {
            // "default" is never stored on a list; even if it were, the Default organization skips the step.
            SeedShared("g2", "default", "default");
            Configurations().InsertOne(Configuration("g1", "default", isProjectFallback: true));

            (await HttpSend("default", purpose: "Invoice")).IsSuccess.Should().BeTrue();

            ExpectSent("T-invoice", "g1");
            ExpectSource("project-fallback");
        }

        [Fact]
        public async Task SharedDefault_AListOnAnotherOrganizationsConfiguration_IsNeverUsed()
        {
            SeedShared("x1", "acme", "globex");

            (await HttpSend("globex", purpose: "Invoice")).IsSuccess.Should().BeTrue();

            ExpectSent("T-invoice", "C-def");
            ExpectSource("project-default");
        }

        [Fact]
        public async Task SharedDefault_AnInboundConfigurationListingTheOrganization_IsNeverUsed()
        {
            Templates().InsertOne(Template("T-invoice", "default", "", name: "Invoice"));
            var doc = Configuration("g2", "default", isInbound: true);
            doc.Add("DefaultForOrganizationIds", new BsonArray { "globex" });
            Configurations().InsertOne(doc);

            (await HttpSend("globex", purpose: "Invoice")).IsSuccess.Should().BeTrue();

            ExpectSent("T-invoice", "C-def");
        }

        internal sealed record LogLine(LogLevel Level, string Message);

        /// <summary>Keeps each formatted line with its level.</summary>
        internal sealed class RecordingLogger : ILogger<MailService>
        {
            private readonly List<LogLine> _lines = [];

            public IReadOnlyList<LogLine> Lines
            {
                get { lock (_lines) return _lines.ToList(); }
            }

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (_lines) _lines.Add(new LogLine(logLevel, formatter(state, exception)));
            }
        }
    }
}
