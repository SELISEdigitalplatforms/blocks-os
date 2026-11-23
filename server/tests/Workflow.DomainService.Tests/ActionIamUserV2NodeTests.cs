using System.Net;
using System.Text;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Logging;
using MongoDB.Bson;
using Moq;
using Newtonsoft.Json.Linq;
using Workflow.DomainService.Entities;
using Workflow.DomainService.Logging;
using Workflow.DomainService.Nodes;
using Workflow.DomainService.Nodes.ActionIamUserV2;
using Workflow.DomainService.Services;

namespace Workflow.DomainService.Tests
{
    /// <summary>IAM User node (v2): requests, validation, tokens, error mapping and redaction, against a stub IAM.</summary>
    public class ActionIamUserV2NodeTests : IDisposable
    {
        private const string Tenant = "tenant-iam";
        private const string BaseUrl = "https://iam.test.local";
        private const string Token = "cc-token-zz-4711";
        private const string DelegatedToken = "dg-token-zz-4712";
        private const string ClientId = "client-1";

        private readonly StubIam _iam = new();
        private readonly Mock<IClientCredentialTokenService> _ccTokens = new();
        private readonly Mock<IWorkflowAuthService> _auth = new();
        private readonly CapturingLogger<WorkflowExecutionLogger> _stageLog = new();
        private readonly List<string> _clientNames = new();
        private string? _baseUrl = BaseUrl + "/";
        private string? _frontendRuntimeIamUrl;
        private TimeSpan _clientTimeout = TimeSpan.FromSeconds(30);

        public ActionIamUserV2NodeTests()
        {
            _ccTokens.Setup(s => s.GetTokenAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(Token);
            _auth.Setup(s => s.CreateBlocksAuthorizationTokenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(DelegatedToken);
        }

        public void Dispose()
        {
            DelegatedTokenContext.Clear();
            TestBlocksContext.Clear();
            GC.SuppressFinalize(this);
        }

        // ---- harness ----------------------------------------------------------------------------------

        private ActionIamUserV2Node Node()
        {
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(It.IsAny<string>()))
                .Returns<string>(name =>
                {
                    _clientNames.Add(name);
                    return new HttpClient(_iam, disposeHandler: false) { Timeout = _clientTimeout };
                });
            var settings = new Dictionary<string, string?>();
            if (_baseUrl is not null) settings[ActionIamUserV2Node.BaseUrlSetting] = _baseUrl;
            if (_frontendRuntimeIamUrl is not null) settings[$"FrontendRuntime:{ActionIamUserV2Node.FrontendRuntimeKey}"] = _frontendRuntimeIamUrl;
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            return new ActionIamUserV2Node(factory.Object, _ccTokens.Object, _auth.Object, configuration);
        }

        private static readonly HashSet<string> NodeKeys = new() { "authenticationType", "clientId", "operation", "apiBaseUrl", "payload" };

        /// <summary>
        /// The node's parameters. Keys of <paramref name="extra"/> that are not node keys become the payload, a JSON
        /// object of literals (a text value with <c>{{…}}</c> is filled in as text).
        /// </summary>
        private static BsonDocument Params(string operation, BsonDocument? extra = null)
        {
            var parameters = new BsonDocument
            {
                { "authenticationType", "clientCredential" },
                { "clientId", ClientId },
                { "operation", operation },
            };
            if (extra is null) return parameters;

            var payload = new BsonDocument();
            foreach (var element in extra)
            {
                if (NodeKeys.Contains(element.Name)) parameters[element.Name] = element.Value;
                else payload[element.Name] = element.Value;
            }
            if (payload.ElementCount > 0 && !extra.Contains("payload"))
                parameters["payload"] = payload.ToJson(new MongoDB.Bson.IO.JsonWriterSettings { OutputMode = MongoDB.Bson.IO.JsonOutputMode.RelaxedExtendedJson });
            return parameters;
        }

        /// <summary>The node's parameters with this payload template text.</summary>
        private static BsonDocument Params(string operation, string payload) => Params(operation, new BsonDocument("payload", payload));

        private static WorkflowItemExecutionEntity Item(int index, BsonDocument? output = null) => new()
        {
            Id = $"item-{index}",
            WorkflowExecutionId = "exec-1",
            TenantId = Tenant,
            NodeId = "upstream",
            NodeExecutionId = "ne-1",
            NodeName = "Upstream",
            Branch = "source",
            ParentItemIds = new List<string>(),
            AncestorMap = new Dictionary<string, string>(),
            Data = new NodeOutputItemData { Output = output ?? new BsonDocument() },
        };

        private NodeExecutionContext Context(
            BsonDocument parameters, IReadOnlyList<WorkflowItemExecutionEntity>? items = null, bool hasUpstream = true,
            CancellationToken cancellationToken = default)
        {
            var inputs = items ?? new List<WorkflowItemExecutionEntity> { Item(0) };
            var execution = new WorkflowExecutionEntity
            {
                Id = "exec-1",
                TenantId = Tenant,
                WorkflowId = "wf-1",
                WorkflowName = "wf",
                WorkflowSnapshot = new WorkflowEntity { ItemId = "wf-1", Name = "wf", TenantId = Tenant },
                TriggerMetadata = new TriggerMetadata(),
                TraceId = "0af7651916cd43dd8448eb211c80319c",
            };
            return new NodeExecutionContext
            {
                WorkflowExecutionId = "exec-1",
                WorkflowId = "wf-1",
                NodeId = "iam-user",
                TenantId = Tenant,
                Parameters = parameters,
                InputItems = inputs,
                IterationCount = inputs.Count,
                HasUpstream = hasUpstream,
                WorkflowContext = new BsonDocument(),
                CancellationToken = cancellationToken,
                Log = new WorkflowExecutionLogger(_stageLog).For(execution).ForNode("iam-user", 1),
            };
        }

        private Task<NodeExecutionResult> Run(BsonDocument parameters, params BsonDocument[] inputs)
            => Node().RunAsync(Context(parameters, inputs.Length == 0
                ? null
                : inputs.Select((output, index) => Item(index, output)).ToList()));

        private static BsonDocument Output(NodeExecutionResult result, int index = 0) => result.OutputItems[index].Data.Output.AsBsonDocument;

        private static BsonDocument SingleOutput(NodeExecutionResult result)
            => result.OutputItems.Should().ContainSingle().Subject.Data.Output.AsBsonDocument;

        private static JObject Body(RecordedRequest request) => JObject.Parse(request.Body!);

        private void AssertNoTokenRequested() => _ccTokens.Verify(s => s.GetTokenAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);

        private static void AssertError(BsonDocument output, string code, string? field = null)
        {
            output["error"].AsBoolean.Should().BeTrue();
            output["code"].AsString.Should().Be(code);
            if (field is not null) output["errors"].AsBsonDocument.Names.Should().Equal(field);
        }

        // ---- requests per operation (H4–H12, C12, C15) -------------------------------------------------

        [Fact]
        public async Task CreateUser_SendsThePayload_ToIamWithBearerAndTenant_AndEmitsSuccess()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":true,"itemId":"u1"}""");
            var parameters = Params("createUser", """
                {
                  "organizationId": "org1",
                  "email": "{{$json.email}}",
                  "firstName": "",
                  "roles": ["editor"],
                  "permissions": [],
                  "sendMail": true,
                  "notifyUser": false
                }
                """);

            var result = await Run(parameters, new BsonDocument("email", "a@x.io"));

            result.IsSuccess.Should().BeTrue();
            var request = _iam.Requests.Should().ContainSingle().Subject;
            request.Method.Should().Be(HttpMethod.Post);
            request.Uri.Should().Be($"{BaseUrl}/api/iam/users/create");
            request.Authorization.Should().Be($"Bearer {Token}");
            request.BlocksKey.Should().Be(Tenant);
            // As written, in order, without the blank firstName.
            request.Body.Should().Be("""{"organizationId":"org1","email":"a@x.io","roles":["editor"],"permissions":[],"sendMail":true,"notifyUser":false}""");
            var output = SingleOutput(result);
            output.Should().BeEquivalentTo(new BsonDocument
            {
                { "operation", "createUser" }, { "status", "success" }, { "userId", "u1" },
                { "organizationId", "org1" }, { "httpStatus", 200 }, { "email", "a@x.io" },
            });
            result.OutputItems[0].ParentItemIds.Should().Equal("item-0");
            _clientNames.Should().OnlyContain(name => name == ActionIamUserV2Node.HttpClientName);
            _ccTokens.Verify(s => s.GetTokenAsync(ClientId, Tenant), Times.Once);
        }

        [Fact]
        public async Task CreateUser_BlankOrganization_IsLeftOut_AndAnAnswerWithoutItemId_IsSuccessWithABlankUserId()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":true}""");

            var result = await Run(Params("createUser", new BsonDocument { { "organizationId", " " }, { "email", "a@x.io" } }));

            _iam.Requests.Should().ContainSingle().Which.Uri.Should().Be($"{BaseUrl}/api/iam/users/create");
            Body(_iam.Requests[0]).ContainsKey("organizationId").Should().BeFalse();
            SingleOutput(result).Should().BeEquivalentTo(new BsonDocument
            {
                { "operation", "createUser" }, { "status", "success" }, { "userId", "" },
                { "organizationId", "" }, { "httpStatus", 200 }, { "email", "a@x.io" },
            });
        }

        [Fact]
        public async Task UpdateUser_NamesTheUserByItemId_InTheUrl_AndSendsThePayload()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":true}""");

            var result = await Run(Params("updateUser", new BsonDocument
            {
                { "itemId", "u/1" }, { "organizationId", "" }, { "firstName", "E2E" }, { "lastName", " " }, { "phoneNumber", "" },
            }));

            var request = _iam.Requests.Single();
            request.Uri.Should().Be($"{BaseUrl}/api/iam/users/u%2F1");
            // Blank fields are left out, so IAM keeps their current values.
            request.Body.Should().Be("""{"itemId":"u/1","firstName":"E2E"}""");
            SingleOutput(result).Should().BeEquivalentTo(new BsonDocument
            {
                { "operation", "updateUser" }, { "status", "success" }, { "userId", "u/1" },
                { "organizationId", "" }, { "httpStatus", 200 },
            });
        }

        [Theory]
        [InlineData("activateUser", "/api/iam/users/activate", """{"userId":"u1","reason":"back from leave"}""")]
        [InlineData("deactivateUser", "/api/iam/users/deactivate", """{"userId":"u1","reason":"back from leave"}""")]
        [InlineData("revokeAccess", "/api/iam/users/revoke-access", """{"userId":"u1","reason":"back from leave"}""")]
        public async Task SingleUserMutations_PostThePayload_ToTheirRoute(string operation, string path, string body)
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":true,"errors":{}}""");

            var result = await Run(Params(operation, new BsonDocument { { "userId", "{{ $json.id }}" }, { "reason", " back from leave " } }),
                new BsonDocument("id", "u1"));

            var request = _iam.Requests.Single();
            request.Uri.Should().Be(BaseUrl + path);
            request.Body.Should().Be(body);
            SingleOutput(result).Should().BeEquivalentTo(new BsonDocument
            {
                { "operation", operation }, { "status", "success" }, { "userId", "u1" },
                { "organizationId", "" }, { "httpStatus", 200 },
            });
        }

        [Fact]
        public async Task GetUsers_SendsThePayload_WithTheDefaultSort_AndEmitsOneItemPerUser()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"data":[{"itemId":"u1","email":"a@x.io"},{"itemId":"u2"}],"totalCount":42,"errors":null}""");

            var result = await Run(Params("getUsers", """
                {
                  "filter": {
                    "name": "ann",
                    "email": "",
                    "accountStates": ["Active", "LockedOut"],
                    "roles": ["viewer", " "],
                    "organizationIds": ["org1"]
                  },
                  "page": 2,
                  "pageSize": 5
                }
                """));

            var request = _iam.Requests.Single();
            request.Uri.Should().Be($"{BaseUrl}/api/iam/users");
            Body(request).Should().BeEquivalentTo(JObject.Parse("""
                {"page":2,"pageSize":5,"sort":{"property":"CreatedDate","isDescending":true},
                 "filter":{"name":"ann","accountStates":["Active","LockedOut"],"roles":["viewer"],"organizationIds":["org1"]}}
                """));
            result.OutputItems.Should().HaveCount(2);
            Output(result).Should().BeEquivalentTo(new BsonDocument
            {
                { "itemId", "u1" }, { "email", "a@x.io" }, { "_page", 2 }, { "_totalCount", 42L },
            });
            result.OutputItems.Should().OnlyContain(i => i.ParentItemIds!.SequenceEqual(new[] { "item-0" }) && !i.IsError);
        }

        [Fact]
        public async Task GetUsers_KeepsTheSortOfThePayload()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"data":[],"totalCount":0}""");

            await Run(Params("getUsers", """{"sort":{"property":"Email","isDescending":false}}"""));

            _iam.Requests.Single().Body.Should().Be("""{"sort":{"property":"Email","isDescending":false}}""");
        }

        [Fact]
        public async Task GetUsers_BlankPayload_SendsOnlyTheSort_AndTheSummaryUsesPage0Size10()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"data":[],"totalCount":0}""");

            var result = await Run(Params("getUsers"));

            _iam.Requests.Single().Body.Should().Be("""{"sort":{"property":"CreatedDate","isDescending":true}}""");
            SingleOutput(result).Should().BeEquivalentTo(new BsonDocument
            {
                { "operation", "getUsers" }, { "users", new BsonArray() }, { "totalCount", 0L }, { "page", 0 }, { "pageSize", 10 },
            });
        }

        [Fact]
        public async Task GetUsers_PastTheEnd_EmitsOneSummaryItemWithIamsTotal()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"data":[],"totalCount":42}""");

            var result = await Run(Params("getUsers", new BsonDocument("page", 5)));

            var output = SingleOutput(result);
            output["totalCount"].ToInt64().Should().Be(42);
            output["page"].AsInt32.Should().Be(5);
            output["users"].AsBsonArray.Should().BeEmpty();
        }

        [Fact]
        public async Task GetUsers_200WithErrors_IsAnIamError_AndNoSummaryItem()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"data":[],"totalCount":0,"errors":{"OrganizationIds":"OrganizationIds_Required_For_Role_Filter"}}""");

            var result = await Run(Params("getUsers", """{"filter":{"roles":["e2e-viewer"]}}"""));

            var output = SingleOutput(result);
            AssertError(output, "iam_error");
            output["httpStatus"].AsInt32.Should().Be(200);
            output["errors"]["OrganizationIds"].AsString.Should().Be("OrganizationIds_Required_For_Role_Filter");
            output.Contains("outcomeUnknown").Should().BeFalse();
        }

        [Fact]
        public async Task GetUser_Found_ReadsTheEncodedId_WithOrganization_AndEmitsData()
        {
            _iam.Enqueue(HttpStatusCode.OK,
                """{"isSuccess":true,"data":{"itemId":"a b","roles":["viewer"],"active":true,"profile":{"lang":"en"}},"totalCount":1}""");

            var result = await Run(Params("getUser", new BsonDocument { { "userId", "a b" }, { "organizationId", "org 1" } }));

            var request = _iam.Requests.Single();
            request.Method.Should().Be(HttpMethod.Get);
            request.Uri.Should().Be($"{BaseUrl}/api/iam/users/a%20b?organizationId=org%201");
            request.Body.Should().BeNull();
            // IAM's user as it is: nested values kept, and none of the node's or the envelope's fields added.
            SingleOutput(result).Should().BeEquivalentTo(new BsonDocument
            {
                { "itemId", "a b" }, { "roles", new BsonArray { "viewer" } }, { "active", true }, { "profile", new BsonDocument("lang", "en") },
            });
        }

        [Theory]
        [InlineData("""{"data":null}""", "user_not_found")]
        [InlineData("""{}""", "user_not_found")]
        [InlineData("""{"data":{}}""", "user_not_in_scope")]
        public async Task GetUser_NullOrEmptyData_IsNotFoundOrNotInScope(string body, string code)
        {
            _iam.Enqueue(HttpStatusCode.OK, body);

            var result = await Run(Params("getUser", new BsonDocument("userId", "u1")));

            _iam.Requests.Single().Uri.Should().Be($"{BaseUrl}/api/iam/users/u1");
            var output = SingleOutput(result);
            AssertError(output, code);
            output["httpStatus"].AsInt32.Should().Be(200);
        }

        [Fact]
        public async Task AssignRoles_SendsThePayload_AndOutputsItsRoles()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":true}""");

            var result = await Run(Params("assignRoles", new BsonDocument
            {
                { "userId", "u1" }, { "organizationId", "org1" }, { "roles", new BsonArray { "editor", "approver" } },
                { "permissions", new BsonArray() }, { "notifyUser", false },
            }));

            var request = _iam.Requests.Single();
            request.Uri.Should().Be($"{BaseUrl}/api/iam/users/access");
            request.Body.Should().Be(
                """{"userId":"u1","organizationId":"org1","roles":["editor","approver"],"permissions":[],"notifyUser":false}""");
            var output = SingleOutput(result);
            output["roles"].AsBsonArray.Select(r => r.AsString).Should().Equal("editor", "approver");
            output["organizationId"].AsString.Should().Be("org1");
            output["httpStatus"].AsInt32.Should().Be(200);
        }

        // ---- output per IAM answer ---------------------------------------------------------------------

        /// <summary>Each operation with a payload that passes the node's own checks.</summary>
        public static TheoryData<string, BsonDocument> EveryOperation() => new()
        {
            { "getUsers", new BsonDocument() },
            { "getUser", new BsonDocument("userId", "u1") },
            { "createUser", new BsonDocument("email", "a@x.io") },
            { "updateUser", new BsonDocument("itemId", "u1") },
            { "activateUser", new BsonDocument("userId", "u1") },
            { "deactivateUser", new BsonDocument("userId", "u1") },
            { "assignRoles", new BsonDocument("userId", "u1") },
            { "revokeAccess", new BsonDocument("userId", "u1") },
        };

        /// <summary>
        /// Every refusal IAM can answer with, for every operation: a 2xx with <c>isSuccess: false</c>, a 2xx with
        /// <c>errors</c>, and a 4xx. Each is one error item naming the operation, with IAM's status and errors, and
        /// never <c>outcomeUnknown</c> (IAM answered, so even a mutation's outcome is known).
        /// </summary>
        [Theory]
        [MemberData(nameof(EveryOperation))]
        public async Task EveryOperation_IamRefusals_AreErrorItems_NamingTheOperation(string operation, BsonDocument payload)
        {
            var refusals = new (HttpStatusCode Status, string Body, string Code, string? ErrorKey)[]
            {
                (HttpStatusCode.OK, """{"isSuccess":false}""", "iam_error", null),
                (HttpStatusCode.OK, """{"isSuccess":true,"data":{"itemId":"u1"},"errors":{"Email":"Email_Taken"}}""", "iam_error", "Email"),
                (HttpStatusCode.BadRequest, """{"errors":{"UserId":"Not_Found"}}""", "iam_bad_request", "UserId"),
            };
            foreach (var refusal in refusals) _iam.Enqueue(refusal.Status, refusal.Body);

            var result = await Run(Params(operation, payload), new BsonDocument(), new BsonDocument(), new BsonDocument());

            result.IsSuccess.Should().BeTrue();
            result.OutputItems.Should().HaveCount(refusals.Length).And.OnlyContain(item => item.IsError);
            for (var index = 0; index < refusals.Length; index++)
            {
                var output = Output(result, index);
                AssertError(output, refusals[index].Code, refusals[index].ErrorKey);
                if (refusals[index].ErrorKey is null) output.Contains("errors").Should().BeFalse();
                output["operation"].AsString.Should().Be(operation);
                output["httpStatus"].AsInt32.Should().Be((int)refusals[index].Status);
                output.Contains("outcomeUnknown").Should().BeFalse();
            }
        }

        [Theory]
        [InlineData("{}")]
        [InlineData("""{"data":null,"totalCount":null}""")]
        [InlineData("""{"data":{"itemId":"u1"},"totalCount":"many"}""")]
        public async Task GetUsers_AnswerWithoutAListOrTotal_EmitsTheEmptySummary(string body)
        {
            _iam.Enqueue(HttpStatusCode.OK, body);

            var result = await Run(Params("getUsers", new BsonDocument { { "page", 1 }, { "pageSize", 20 } }));

            SingleOutput(result).Should().BeEquivalentTo(new BsonDocument
            {
                { "operation", "getUsers" }, { "users", new BsonArray() }, { "totalCount", 0L }, { "page", 1 }, { "pageSize", 20 },
            });
        }

        [Theory]
        [InlineData("""{"userId":"u1","roles":["editor",{{ $json.n }},true]}""", new[] { "editor" })]
        [InlineData("""{"userId":"u1"}""", new string[0])]
        public async Task AssignRoles_OutputsOnlyTheTextRolesSent(string payload, string[] expected)
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":true}""");

            var result = await Run(Params("assignRoles", payload), new BsonDocument("n", 5));

            var output = SingleOutput(result);
            output["roles"].AsBsonArray.Select(r => r.AsString).Should().Equal(expected);
            output["userId"].AsString.Should().Be("u1");
            output["status"].AsString.Should().Be("success");
        }

        // ---- enum keys (H19, C1, C13) ------------------------------------------------------------------

        public static TheoryData<BsonValue> CreateUserForms() => new() { "createUser", "CreateUser", "CREATEUSER", 2, "2" };

        [Theory]
        [MemberData(nameof(CreateUserForms))]
        public async Task Operation_AcceptsTheNameInAnyCaseAndTheIndex_AndOutputsTheCamelCaseName(BsonValue form)
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":true,"itemId":"u1"}""");
            var parameters = Params("x", new BsonDocument { { "email", "a@x.io" }, { "organizationId", "org1" } });
            parameters["operation"] = form;

            var result = await Run(parameters);

            _iam.Requests.Single().Uri.Should().EndWith("/users/create");
            SingleOutput(result)["operation"].AsString.Should().Be("createUser");
        }

        [Fact]
        public async Task Operation_MissingOrNull_DefaultsToGetUsers()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"data":[],"totalCount":0}""");
            _iam.Enqueue(HttpStatusCode.OK, """{"data":[],"totalCount":0}""");
            var missing = Params("x");
            missing.Remove("operation");
            var explicitNull = Params("x");
            explicitNull["operation"] = BsonNull.Value;

            (await Run(missing)).IsSuccess.Should().BeTrue();
            (await Run(explicitNull)).IsSuccess.Should().BeTrue();

            _iam.Requests.Should().OnlyContain(r => r.Uri == $"{BaseUrl}/api/iam/users");
        }

        public static TheoryData<string, BsonValue> BadEnumForms() => new()
        {
            { "operation", "foo" }, { "operation", "" }, { "operation", 99 }, { "operation", "99" }, { "operation", -1 }, { "operation", 2.5 },
            { "authenticationType", "foo" }, { "authenticationType", "" }, { "authenticationType", 99 },
            { "authenticationType", "99" }, { "authenticationType", -1 }, { "authenticationType", 2.5 },
        };

        [Theory]
        [MemberData(nameof(BadEnumForms))]
        public async Task EnumKeys_BlankUnknownOrUndefined_FailTheNode_WithoutTheValue_AndWithoutHttp(string key, BsonValue value)
        {
            var parameters = Params("getUsers");
            parameters[key] = value;

            var result = await Run(parameters);

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Be($"Parameter '{key}' has the wrong shape and could not be read.");
            _iam.Requests.Should().BeEmpty();
            AssertNoTokenRequested();
        }

        [Fact]
        public async Task UndefinedEnumIndex_FailsTheNode_EvenWithZeroItems()
        {
            var parameters = Params("getUsers");
            parameters["operation"] = 8;

            var result = await Node().RunAsync(Context(parameters, new List<WorkflowItemExecutionEntity>(), hasUpstream: true));

            result.IsSuccess.Should().BeFalse();
        }

        public static TheoryData<BsonValue> BlocksAuthenticationForms() => new() { "blocksAuthentication", "BlocksAuthentication", "BLOCKSAUTHENTICATION", 1, "1" };

        [Theory]
        [MemberData(nameof(BlocksAuthenticationForms))]
        public async Task AuthenticationType_AcceptsTheNameInAnyCaseAndTheIndex(BsonValue form)
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"data":[],"totalCount":0}""");
            var parameters = Params("getUsers");
            parameters["authenticationType"] = form;

            await Run(parameters);

            _iam.Requests.Single().Authorization.Should().Be($"Bearer {DelegatedToken}");
            AssertNoTokenRequested();
        }

        [Fact]
        public async Task AuthenticationType_Missing_DefaultsToClientCredential()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"data":[],"totalCount":0}""");
            var parameters = Params("getUsers");
            parameters.Remove("authenticationType");

            await Run(parameters);

            _iam.Requests.Single().Authorization.Should().Be($"Bearer {Token}");
        }

        // ---- configuration (C1, C2, C22) --------------------------------------------------------------

        [Theory]
        [InlineData("")]
        [InlineData("  ")]
        public async Task ClientCredential_WithoutClientId_FailsEveryItem_InvalidConfiguration(string clientId)
        {
            var result = await Run(Params("getUsers", new BsonDocument("clientId", clientId)), new BsonDocument(), new BsonDocument());

            result.IsSuccess.Should().BeTrue();
            result.OutputItems.Should().HaveCount(2).And.OnlyContain(i => i.IsError);
            AssertError(Output(result), "invalid_configuration", "clientId");
            _iam.Requests.Should().BeEmpty();
            AssertNoTokenRequested();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("iam.test.local")]
        [InlineData("/api")]
        [InlineData("ftp://iam.test.local")]
        [InlineData("https://iam.test.local?x=1")]
        [InlineData("https://iam.test.local/#f")]
        [InlineData("https://u:x@iam.test.local")]
        public async Task UnusableIamBaseUrl_FailsEveryItem_BeforeAnyTokenRequest(string? baseUrl)
        {
            _baseUrl = baseUrl;

            var result = await Run(Params("getUsers"));

            var output = SingleOutput(result);
            AssertError(output, "invalid_configuration");
            output["message"].AsString.Should().Be(ActionIamUserV2Node.BaseUrlNotConfiguredMessage);
            _iam.Requests.Should().BeEmpty();
            AssertNoTokenRequested();
        }

        [Theory]
        [InlineData("https://attacker.example/")]
        [InlineData("ftp://node-iam.test.local")]
        [InlineData("  ")]
        public async Task SavedNodeApiBaseUrl_IsIgnored_TheServerSettingIsUsed(string saved)
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"data":[],"totalCount":0}""");

            await Run(Params("getUsers", new BsonDocument { { "apiBaseUrl", saved } }));

            _iam.Requests.Single().Uri.Should().Be($"{BaseUrl}/api/iam/users");
        }

        [Fact]
        public async Task SavedNodeApiBaseUrl_IsIgnored_EvenWhenTheServerHasNone()
        {
            _baseUrl = null;

            var result = await Run(Params("getUsers", new BsonDocument { { "apiBaseUrl", "https://attacker.example" } }));

            AssertError(SingleOutput(result), "invalid_configuration");
            _iam.Requests.Should().BeEmpty();
            AssertNoTokenRequested();
        }

        [Theory]
        [InlineData(null, "https://console-iam.test.local/api/iam/users")]
        [InlineData("  ", "https://console-iam.test.local/api/iam/users")]
        [InlineData(BaseUrl, BaseUrl + "/api/iam/users")]
        public async Task IamBaseUrl_WhenBlank_FallsBackToTheConsolesIamBaseUrl(string? setting, string expected)
        {
            _baseUrl = setting;
            _frontendRuntimeIamUrl = "https://console-iam.test.local/";
            _iam.Enqueue(HttpStatusCode.OK, """{"data":[],"totalCount":0}""");

            await Run(Params("getUsers"));

            _iam.Requests.Single().Uri.Should().Be(expected);
        }

        [Fact]
        public async Task BaseUrlWithAPath_IsKept_AndTheTrailingSlashTrimmed()
        {
            _baseUrl = " http://iam.internal:8080/iam/ ";
            _iam.Enqueue(HttpStatusCode.OK, """{"data":[],"totalCount":0}""");

            await Run(Params("getUsers"));

            _iam.Requests.Single().Uri.Should().Be("http://iam.internal:8080/iam/api/iam/users");
        }

        [Fact]
        public async Task UnknownOrImportedClientId_FailsTokenUnavailable_OncePerRun_WithoutIamRequests()
        {
            _ccTokens.Setup(s => s.GetTokenAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync((string?)null);

            var result = await Run(Params("getUsers"), new BsonDocument(), new BsonDocument(), new BsonDocument());

            result.OutputItems.Should().HaveCount(3);
            foreach (var item in result.OutputItems)
            {
                var output = item.Data.Output.AsBsonDocument;
                AssertError(output, "token_unavailable");
                output["message"].AsString.Should().Be(
                    "Client credential token could not be obtained (missing or inactive credential, unreadable secret, or token request refused).");
            }
            _ccTokens.Verify(s => s.GetTokenAsync(ClientId, Tenant), Times.Once);
            _iam.Requests.Should().BeEmpty();
        }

        [Fact]
        public async Task ClientCredentialLookupThrowing_IsTokenUnavailable_WithoutTheExceptionText()
        {
            _ccTokens.Setup(s => s.GetTokenAsync(It.IsAny<string>(), It.IsAny<string>()))
                .ThrowsAsync(new InvalidOperationException("db said zz-marker-secret"));

            var result = await Run(Params("getUsers"));

            var output = SingleOutput(result);
            AssertError(output, "token_unavailable");
            output.ToJson().Should().NotContain("zz-marker-secret");
        }

        // ---- Blocks Authentication (H13, C4) -----------------------------------------------------------

        [Fact]
        public async Task BlocksAuthentication_SendsTheDelegatedToken_NeverTheCallersOwnToken()
        {
            TestBlocksContext.Set(Tenant);
            DelegatedTokenContext.Set("dg_" + new string('a', 64)); // e.g. an Action-triggered run inheriting a grant
            _iam.Enqueue(HttpStatusCode.OK, """{"data":[],"totalCount":0}""");
            _iam.Enqueue(HttpStatusCode.OK, """{"data":[],"totalCount":0}""");
            using var cts = new CancellationTokenSource();

            var parameters = Params("getUsers", new BsonDocument { { "authenticationType", "blocksAuthentication" }, { "clientId", "" } });
            await Node().RunAsync(Context(parameters, new List<WorkflowItemExecutionEntity> { Item(0), Item(1) }, cancellationToken: cts.Token));

            _iam.Requests.Should().HaveCount(2).And.OnlyContain(r => r.Authorization == $"Bearer {DelegatedToken}");
            _auth.Verify(s => s.CreateBlocksAuthorizationTokenAsync(cts.Token), Times.Once);
        }

        [Fact]
        public async Task BlocksAuthentication_WithoutAGrant_FailsEveryItem_WithTheDefaultMessage()
        {
            DelegatedTokenContext.Clear();
            _auth.Setup(s => s.CreateBlocksAuthorizationTokenAsync(It.IsAny<CancellationToken>())).ReturnsAsync((string?)null);

            var result = await Run(Params("getUsers", new BsonDocument("authenticationType", "blocksAuthentication")),
                new BsonDocument(), new BsonDocument());

            foreach (var item in result.OutputItems)
            {
                var output = item.Data.Output.AsBsonDocument;
                AssertError(output, "no_delegated_token");
                output["message"].AsString.Should().Be(NoDelegatedTokenException.DefaultMessage);
            }
            _auth.Verify(s => s.CreateBlocksAuthorizationTokenAsync(It.IsAny<CancellationToken>()), Times.Once);
            _iam.Requests.Should().BeEmpty();
        }

        [Fact]
        public async Task BlocksAuthentication_GrantRefused_UsesTheRefusedMessage()
        {
            DelegatedTokenContext.Set("dg_" + new string('b', 64));
            _auth.Setup(s => s.CreateBlocksAuthorizationTokenAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("x"));

            var result = await Run(Params("getUsers", new BsonDocument("authenticationType", "blocksAuthentication")));

            var output = SingleOutput(result);
            AssertError(output, "no_delegated_token");
            output["message"].AsString.Should().Be(NoDelegatedTokenException.RefusedMessage);
        }

        // ---- tokens and 401 (H14, C3, C7) --------------------------------------------------------------

        [Fact]
        public async Task Token_IsRequestedOncePerRun_AndNeverWhenEveryItemFailsValidation()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"data":{"itemId":"u1"}}""");
            _iam.Enqueue(HttpStatusCode.OK, """{"data":{"itemId":"u3"}}""");

            await Run(Params("getUser", new BsonDocument("userId", "{{$json.id}}")),
                new BsonDocument("id", "u1"), new BsonDocument("id", ""), new BsonDocument("id", "u3"));
            _ccTokens.Verify(s => s.GetTokenAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Once);
            _iam.Requests.Should().HaveCount(2);

            _ccTokens.Invocations.Clear();
            await Run(Params("getUser", new BsonDocument("userId", "")), new BsonDocument(), new BsonDocument());
            AssertNoTokenRequested();
        }

        [Fact]
        public async Task ClientCredential_401_GetsOneNewToken_AndRepeatsThatRequestOnce()
        {
            _ccTokens.SetupSequence(s => s.GetTokenAsync(It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync("old-token").ReturnsAsync("new-token");
            _iam.Enqueue(HttpStatusCode.Unauthorized, "");
            _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":true}""");
            _iam.Enqueue(HttpStatusCode.Unauthorized, "");

            var result = await Run(Params("deactivateUser", new BsonDocument("userId", "u1")), new BsonDocument(), new BsonDocument());

            _iam.Requests.Select(r => r.Authorization).Should().Equal("Bearer old-token", "Bearer new-token", "Bearer new-token");
            Output(result, 0)["status"].AsString.Should().Be("success");
            AssertError(Output(result, 1), "iam_unauthorized");
            Output(result, 1)["httpStatus"].AsInt32.Should().Be(401);
            _ccTokens.Verify(s => s.GetTokenAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Exactly(2));
            _stageLog.Lines.Count(l => l.Contains("[wf:node.iamUser.token]")).Should().Be(2);
        }

        [Fact]
        public async Task ClientCredential_401Twice_IsUnauthorized()
        {
            _iam.Enqueue(HttpStatusCode.Unauthorized, "");
            _iam.Enqueue(HttpStatusCode.Unauthorized, "");

            var result = await Run(Params("getUsers"));

            _iam.Requests.Should().HaveCount(2);
            AssertError(SingleOutput(result), "iam_unauthorized");
        }

        [Fact]
        public async Task ClientCredential_401_RefreshReturningNothing_IsTokenUnavailable_ForThisAndLaterItems()
        {
            _ccTokens.SetupSequence(s => s.GetTokenAsync(It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync("old-token").ReturnsAsync((string?)null);
            _iam.Enqueue(HttpStatusCode.Unauthorized, "");

            var result = await Run(Params("getUsers"), new BsonDocument(), new BsonDocument());

            _iam.Requests.Should().ContainSingle();
            AssertError(Output(result, 0), "token_unavailable");
            AssertError(Output(result, 1), "token_unavailable");
            _ccTokens.Verify(s => s.GetTokenAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Exactly(2));
        }

        [Fact]
        public async Task BlocksAuthentication_401_IsUnauthorized_WithoutRepeat()
        {
            _iam.Enqueue(HttpStatusCode.Unauthorized, "");

            var result = await Run(Params("getUsers", new BsonDocument("authenticationType", "blocksAuthentication")));

            _iam.Requests.Should().ContainSingle();
            AssertError(SingleOutput(result), "iam_unauthorized");
            _auth.Verify(s => s.CreateBlocksAuthorizationTokenAsync(It.IsAny<CancellationToken>()), Times.Once);
        }

        // ---- IAM answers (C6, C8, C9, C14) -------------------------------------------------------------

        [Theory]
        [InlineData(HttpStatusCode.BadRequest, "iam_bad_request")]
        [InlineData(HttpStatusCode.Forbidden, "iam_forbidden")]
        [InlineData(HttpStatusCode.TooManyRequests, "iam_rate_limited")]
        [InlineData(HttpStatusCode.InternalServerError, "iam_error")]
        public async Task ErrorStatuses_MapToTheirCode_WithStatusAndErrors_AndTheNextItemRuns(HttpStatusCode status, string code)
        {
            _iam.Enqueue(status, """{"isSuccess":false,"errors":{"Roles":"Access_Grant_Not_Allowed"}}""");
            _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":true}""");

            var result = await Run(Params("deactivateUser", new BsonDocument("userId", "u1")), new BsonDocument(), new BsonDocument());

            result.IsSuccess.Should().BeTrue();
            var output = Output(result, 0);
            AssertError(output, code);
            output["httpStatus"].AsInt32.Should().Be((int)status);
            output["errors"]["Roles"].AsString.Should().Be("Access_Grant_Not_Allowed");
            output.Contains("outcomeUnknown").Should().BeFalse();
            Output(result, 1)["status"].AsString.Should().Be("success");
            _iam.Requests.Should().HaveCount(2);
        }

        [Fact]
        public async Task Errors_AreBoundedTo10EntriesOf300Characters()
        {
            var errors = string.Join(",", Enumerable.Range(0, 15).Select(i => $"\"k{i}\":\"{new string('x', 400)}\""));
            _iam.Enqueue(HttpStatusCode.BadRequest, $"{{\"errors\":{{{errors}}}}}");

            var result = await Run(Params("getUsers"));

            var bounded = SingleOutput(result)["errors"].AsBsonDocument;
            bounded.ElementCount.Should().Be(10);
            bounded.Values.Should().OnlyContain(v => v.AsString.Length == 300);
        }

        [Theory]
        [InlineData("not json")]
        [InlineData("""{"message":"no errors here"}""")]
        [InlineData("""{"errors":[]}""")]
        public async Task ErrorBodies_WithoutReadableErrors_HaveNoErrorsKey(string body)
        {
            _iam.Enqueue(HttpStatusCode.BadRequest, body);

            var result = await Run(Params("getUsers"));

            var output = SingleOutput(result);
            AssertError(output, "iam_bad_request");
            output.Contains("errors").Should().BeFalse();
        }

        [Fact]
        public async Task ErrorListsAndTextAreKept()
        {
            _iam.Enqueue(HttpStatusCode.BadRequest, """{"errors":["first",{"a":1}]}""");
            _iam.Enqueue(HttpStatusCode.BadRequest, """{"errors":"only text"}""");

            var result = await Run(Params("getUsers"), new BsonDocument(), new BsonDocument());

            Output(result, 0)["errors"].AsBsonDocument.Should().BeEquivalentTo(new BsonDocument { { "0", "first" }, { "1", """{"a":1}""" } });
            Output(result, 1)["errors"].AsBsonDocument.Should().BeEquivalentTo(new BsonDocument("0", "only text"));
        }

        [Fact]
        public async Task SuccessWithIsSuccessFalse_IsAnIamError()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":false}""");

            var result = await Run(Params("activateUser", new BsonDocument { { "userId", "u1" }, { "reason", "back again" } }));

            var output = SingleOutput(result);
            AssertError(output, "iam_error");
            output.Contains("errors").Should().BeFalse();
            output.Contains("outcomeUnknown").Should().BeFalse();
        }

        [Fact]
        public async Task Timeout_OnAMutation_IsIamTimeout_WithOutcomeUnknown_AndNoRetry()
        {
            _clientTimeout = TimeSpan.FromMilliseconds(100);
            _iam.EnqueueHang();

            var result = await Run(Params("deactivateUser", new BsonDocument("userId", "u1")));

            _iam.Requests.Should().ContainSingle();
            var output = SingleOutput(result);
            AssertError(output, "iam_timeout");
            output["outcomeUnknown"].AsBoolean.Should().BeTrue();
        }

        [Fact]
        public async Task SlowBody_CountsAgainstTheSameTimeout()
        {
            _clientTimeout = TimeSpan.FromMilliseconds(150);
            _iam.Enqueue(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new HangingStream()) });

            var result = await Run(Params("deactivateUser", new BsonDocument("userId", "u1")));

            AssertError(SingleOutput(result), "iam_timeout");
        }

        [Theory]
        [InlineData("deactivateUser", true)]
        [InlineData("getUsers", false)]
        public async Task TransportFailure_IsIamUnreachable_OutcomeUnknownOnlyForMutations(string operation, bool outcomeUnknown)
        {
            _iam.Enqueue(_ => throw new HttpRequestException("connection refused to iam.test.local"));

            var result = await Run(Params(operation, new BsonDocument("userId", "u1")));

            var output = SingleOutput(result);
            AssertError(output, "iam_unreachable");
            output.Contains("outcomeUnknown").Should().Be(outcomeUnknown);
            output.ToJson().Should().NotContain("iam.test.local");
        }

        [Theory]
        [InlineData(HttpStatusCode.OK, true)]
        [InlineData(HttpStatusCode.BadRequest, false)]
        public async Task BodyReadFailure_IsIamUnreachable_OutcomeUnknownOnlyForALost2xx(HttpStatusCode status, bool outcomeUnknown)
        {
            _iam.Enqueue(_ => new HttpResponseMessage(status) { Content = new StreamContent(new FailingStream()) });

            var result = await Run(Params("deactivateUser", new BsonDocument("userId", "u1")));

            var output = SingleOutput(result);
            AssertError(output, "iam_unreachable");
            output["httpStatus"].AsInt32.Should().Be((int)status);
            output.Contains("outcomeUnknown").Should().Be(outcomeUnknown);
        }

        [Fact]
        public async Task SlowBodyOfARefusal_IsATimeout_WithoutOutcomeUnknown()
        {
            _clientTimeout = TimeSpan.FromMilliseconds(150);
            _iam.Enqueue(_ => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StreamContent(new HangingStream()) });

            var result = await Run(Params("deactivateUser", new BsonDocument("userId", "u1")));

            var output = SingleOutput(result);
            AssertError(output, "iam_timeout");
            output.Contains("outcomeUnknown").Should().BeFalse();
        }

        [Fact]
        public async Task DelegatedTokenProviderTimingOut_IsNoDelegatedToken_NotANodeFailure()
        {
            _auth.Setup(s => s.CreateBlocksAuthorizationTokenAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new TaskCanceledException());

            var result = await Run(Params("getUsers", new BsonDocument("authenticationType", "blocksAuthentication")));

            result.IsSuccess.Should().BeTrue();
            AssertError(SingleOutput(result), "no_delegated_token");
        }

        [Fact]
        public async Task CancellationDuringAReusedTokenFailure_StillPropagates()
        {
            using var cts = new CancellationTokenSource();
            _ccTokens.Setup(s => s.GetTokenAsync(It.IsAny<string>(), It.IsAny<string>()))
                .Callback(() => cts.Cancel())
                .ReturnsAsync((string?)null);

            var act = () => Node().RunAsync(Context(Params("getUsers"), new List<WorkflowItemExecutionEntity> { Item(0), Item(1) },
                cancellationToken: cts.Token));

            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        [Theory]
        [InlineData("deactivateUser", HttpStatusCode.OK, true)]
        [InlineData("deactivateUser", HttpStatusCode.BadRequest, false)]
        [InlineData("getUsers", HttpStatusCode.OK, false)]
        public async Task OversizedBody_IsResponseTooLarge(string operation, HttpStatusCode status, bool outcomeUnknown)
        {
            _iam.Enqueue(_ =>
            {
                var content = new ByteArrayContent(Array.Empty<byte>());
                content.Headers.ContentLength = 11L * 1024 * 1024;
                return new HttpResponseMessage(status) { Content = content };
            });

            var result = await Run(Params(operation, new BsonDocument("userId", "u1")));

            var output = SingleOutput(result);
            AssertError(output, "response_too_large");
            output.Contains("outcomeUnknown").Should().Be(outcomeUnknown);
        }

        [Theory]
        [InlineData("deactivateUser", true)]
        [InlineData("getUser", false)]
        public async Task NonJsonSuccess_IsAnIamError_OutcomeUnknownOnlyForMutations(string operation, bool outcomeUnknown)
        {
            _iam.Enqueue(HttpStatusCode.OK, "<html>ok</html>");

            var result = await Run(Params(operation, new BsonDocument("userId", "u1")));

            var output = SingleOutput(result);
            AssertError(output, "iam_error");
            output["httpStatus"].AsInt32.Should().Be(200);
            output.Contains("outcomeUnknown").Should().Be(outcomeUnknown);
        }

        [Fact]
        public async Task Redirect_IsNotFollowed_AndIsAnIamError()
        {
            _iam.Enqueue(_ =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.Found) { Content = new StringContent("") };
                response.Headers.Location = new Uri("https://elsewhere.example/steal");
                return response;
            });

            var result = await Run(Params("deactivateUser", new BsonDocument("userId", "u1")));

            _iam.Requests.Should().ContainSingle();
            var output = SingleOutput(result);
            AssertError(output, "iam_error");
            output["httpStatus"].AsInt32.Should().Be(302);
            output.Contains("outcomeUnknown").Should().BeFalse();
        }

        [Fact]
        public async Task UnexpectedHandlerException_IsIamUnreachable_WithoutTheRawText()
        {
            _iam.Enqueue(_ => throw new InvalidOperationException("raw zz-marker-text"));

            var result = await Run(Params("getUsers"));

            var output = SingleOutput(result);
            AssertError(output, "iam_unreachable");
            output.Contains("outcomeUnknown").Should().BeFalse();
            output.ToJson().Should().NotContain("zz-marker-text");
        }

        [Fact]
        public async Task GetUsers_NonObjectEntries_AreWrapped()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"data":["u1",null],"totalCount":2}""");

            var result = await Run(Params("getUsers"));

            Output(result, 0)["value"].AsString.Should().Be("u1");
            Output(result, 1)["value"].IsBsonNull.Should().BeTrue();
        }

        // ---- the user ID in the URL (C5, Q1) -----------------------------------------------------------

        public static TheoryData<string, BsonDocument, string> InvalidPathUserIds() => new()
        {
            { "getUser", new BsonDocument("userId", " "), "userId" },
            { "getUser", new BsonDocument(), "userId" },
            { "getUser", new BsonDocument("userId", new BsonArray { "u1" }), "userId" },
            { "getUser", new BsonDocument("userId", new string('u', 129)), "userId" },
            { "updateUser", new BsonDocument("itemId", "create"), "itemId" },
            { "updateUser", new BsonDocument("itemId", "Activate"), "itemId" },
            { "updateUser", new BsonDocument("userId", "u1"), "itemId" },
            { "getUser", new BsonDocument("userId", "DEACTIVATE"), "userId" },
            { "getUser", new BsonDocument("userId", "access"), "userId" },
            { "getUser", new BsonDocument("userId", "revoke-access"), "userId" },
            { "updateUser", new BsonDocument("itemId", "."), "itemId" },
            { "getUser", new BsonDocument("userId", " .. "), "userId" },
        };

        [Theory]
        [MemberData(nameof(InvalidPathUserIds))]
        public async Task PathUserId_FailsTheItem_NamingTheKey_WithoutTokenOrHttp(string operation, BsonDocument fields, string key)
        {
            var result = await Run(Params(operation, new BsonDocument("payload", fields.ToJson())));

            var output = SingleOutput(result);
            AssertError(output, "validation_failed", key);
            output["operation"].AsString.Should().Be(operation);
            output["message"].AsString.Should().Be(output["errors"][key].AsString);
            _iam.Requests.Should().BeEmpty();
            AssertNoTokenRequested();
        }

        [Theory]
        [InlineData("createUser", """{"email":" "}""")]
        [InlineData("activateUser", """{"userId":"u1","reason":"ok"}""")]
        [InlineData("assignRoles", """{"userId":"u1","roles":[" "]}""")]
        [InlineData("deactivateUser", """{"userId":"create"}""")]
        [InlineData("getUsers", """{"page":-1,"pageSize":101,"filter":{"accountStates":["Bogus"]}}""")]
        public async Task BodyValues_AreNotChecked_IamDecides(string operation, string payload)
        {
            _iam.Enqueue(HttpStatusCode.BadRequest, """{"errors":{"Field":"Invalid"}}""");

            var result = await Run(Params(operation, payload));

            _iam.Requests.Should().ContainSingle();
            var output = SingleOutput(result);
            AssertError(output, "iam_bad_request");
            output["errors"]["Field"].AsString.Should().Be("Invalid");
        }

        [Fact]
        public async Task ValidationFailure_DoesNotStopTheNextItem()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"data":{"itemId":"u1"}}""");

            var result = await Run(Params("getUser", new BsonDocument("userId", "{{$json.id}}")),
                new BsonDocument("id", "create"), new BsonDocument("id", "u1"));

            AssertError(Output(result, 0), "validation_failed", "userId");
            Output(result, 1)["itemId"].AsString.Should().Be("u1");
        }

        [Fact]
        public async Task UserIdOf128Characters_IsAccepted()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"data":{"itemId":"x"}}""");

            await Run(Params("getUser", new BsonDocument("userId", new string('u', 128))));

            _iam.Requests.Should().ContainSingle();
        }

        // ---- the payload template (H21, C21, C23) ------------------------------------------------------

        [Fact]
        public async Task BareListExpression_IsFilledInAsTheStoredArray_PerItem()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":true}""");
            _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":true}""");

            await Run(Params("assignRoles", """{"userId": "u1", "roles": {{ $json.roles }}}"""),
                new BsonDocument("roles", new BsonArray { "editor", "approver" }), new BsonDocument("roles", new BsonArray { "viewer" }));

            Body(_iam.Requests[0])["roles"]!.ToObject<string[]>().Should().Equal("editor", "approver");
            Body(_iam.Requests[1])["roles"]!.ToObject<string[]>().Should().Equal("viewer");
        }

        [Fact]
        public async Task ListEntries_MixExpressionsAndLiterals_AndBlankEntriesAreLeftOut()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":true}""");

            await Run(Params("assignRoles", """{"userId": "u1", "roles": ["{{ $json.r }}", "viewer", "{{ $json.missing }}"]}"""),
                new BsonDocument("r", "editor"));

            Body(_iam.Requests.Single())["roles"]!.ToObject<string[]>().Should().Equal("editor", "viewer");
        }

        [Fact]
        public async Task BareSwitchAndNumberExpressions_KeepTheirType_AndQuotedOnesAreText()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"data":[],"totalCount":0}""");
            _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":true}""");

            await Run(Params("getUsers", """{"page": {{ $json.p }}, "pageSize": {{ $json.size }}, "filter": {"name": "{{ $json.p }}"}}"""),
                new BsonDocument { { "p", 3 }, { "size", 20.0 } });
            await Run(Params("revokeAccess", """{"userId": "{{ $json.id }}", "notifyUser": {{ $json.n }}}"""),
                new BsonDocument { { "id", 42 }, { "n", false } });

            var getUsers = Body(_iam.Requests[0]);
            getUsers["page"]!.Type.Should().Be(JTokenType.Integer);
            getUsers["page"]!.Value<int>().Should().Be(3);
            getUsers["pageSize"]!.Value<double>().Should().Be(20);
            getUsers["filter"]!["name"]!.Type.Should().Be(JTokenType.String);
            var revoke = Body(_iam.Requests[1]);
            revoke["userId"]!.Value<string>().Should().Be("42");
            revoke["notifyUser"]!.Type.Should().Be(JTokenType.Boolean);
            revoke["notifyUser"]!.Value<bool>().Should().BeFalse();
        }

        [Fact]
        public async Task TextValues_AreEscaped_SoAValueCannotAddKeys()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":true,"itemId":"u1"}""");

            await Run(Params("createUser", """{"email": "{{ $json.email }}"}"""),
                new BsonDocument("email", "a@x.io\", \"roles\": [\"admin\"]"));

            var body = Body(_iam.Requests.Single());
            body.Properties().Select(p => p.Name).Should().Equal("email");
            body["email"]!.Value<string>().Should().Be("a@x.io\", \"roles\": [\"admin\"]");
        }

        [Fact]
        public async Task MissingValuesAndNulls_AreLeftOut_AtEveryLevel()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":true,"itemId":"u1"}""");

            await Run(Params("createUser", """
                {"email": "a@x.io", "organizationId": null, "roles": {{ $json.missing }}, "sendMail": {{ $json.missing }},
                 "nested": {"a": "", "b": null, "c": " x "}}
                """));

            _iam.Requests.Single().Body.Should().Be("""{"email":"a@x.io","nested":{"c":"x"}}""");
        }

        [Theory]
        [InlineData("[1, 2]")]
        [InlineData("\"text\"")]
        [InlineData("{\"email\": ")]
        [InlineData("{\"email\": \"a\"} trailing")]
        [InlineData("{\"email\": \"a\", \"email\": \"b\"}")]
        [InlineData("{\"roles\": {{ $json.roles }} oops}")]
        public async Task PayloadThatIsNotAJsonObject_FailsTheItem_WithoutItsText_TokenOrHttp(string payload)
        {
            var result = await Run(Params("createUser", payload), new BsonDocument("roles", new BsonArray { "secret-role" }));

            var output = SingleOutput(result);
            AssertError(output, "invalid_payload");
            output["message"].AsString.Should().Be(ActionIamUserV2Node.InvalidPayloadMessage);
            output.ToJson().Should().NotContain("secret-role").And.NotContain("email");
            _iam.Requests.Should().BeEmpty();
            AssertNoTokenRequested();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        public async Task BlankPayload_SendsAnEmptyBody(string? payload)
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":true}""");
            var parameters = Params("deactivateUser");
            if (payload is not null) parameters["payload"] = payload;

            await Run(parameters);

            _iam.Requests.Single().Body.Should().Be("{}");
        }

        // ---- items, cancellation, logs (C11, C18, H14) -------------------------------------------------

        [Fact]
        public async Task UpstreamWithZeroItems_DoesNothing()
        {
            var result = await Node().RunAsync(Context(Params("getUsers"), new List<WorkflowItemExecutionEntity>(), hasUpstream: true));

            result.IsSuccess.Should().BeTrue();
            result.OutputItems.Should().BeEmpty();
            _iam.Requests.Should().BeEmpty();
            AssertNoTokenRequested();
        }

        [Fact]
        public async Task NoUpstream_RunsOnceStandalone_WithNoParent()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"data":[],"totalCount":0}""");

            var result = await Node().RunAsync(Context(Params("getUsers"), new List<WorkflowItemExecutionEntity>(), hasUpstream: false));

            _iam.Requests.Should().ContainSingle();
            result.OutputItems.Should().ContainSingle().Which.ParentItemIds.Should().BeEmpty();
        }

        [Fact]
        public async Task Cancellation_Propagates()
        {
            using var cts = new CancellationTokenSource();
            _iam.Enqueue(_ =>
            {
                cts.Cancel();
                throw new TaskCanceledException();
            });

            var act = () => Node().RunAsync(Context(Params("getUsers"), cancellationToken: cts.Token));

            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        [Fact]
        public async Task Cancellation_IsRecheckedAfterTheToken_BeforeAnyIamRequest()
        {
            using var cts = new CancellationTokenSource();
            _ccTokens.Setup(s => s.GetTokenAsync(It.IsAny<string>(), It.IsAny<string>()))
                .Callback(() => cts.Cancel())
                .ReturnsAsync(Token);

            var act = () => Node().RunAsync(Context(Params("getUsers"), cancellationToken: cts.Token));

            await act.Should().ThrowAsync<OperationCanceledException>();
            _iam.Requests.Should().BeEmpty();
        }

        [Fact]
        public async Task Logs_CarryCountsAndCodesOnly_NeverTokensBodiesPiiOrTheBaseUrl()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":true,"itemId":"u1"}""");
            _iam.Enqueue(HttpStatusCode.BadRequest, """{"errors":{"Email":"pii-zz@x.io"}}""");
            var parameters = Params("createUser", new BsonDocument
            {
                { "email", "{{$json.email}}" }, { "firstName", "Annzz" }, { "lastName", "Leezz" }, { "phoneNumber", "+1555000zz" },
                { "organizationId", "org1" },
            });

            var result = await Run(parameters, new BsonDocument("email", "pii-zz@x.io"), new BsonDocument("email", "b-zz@x.io"));

            var lines = _stageLog.Lines;
            lines.Should().Contain(l => l.Contains("[wf:node.iamUser.token]"));
            lines.Should().Contain(l => l.Contains("[wf:node.iamUser.sending]"));
            lines.Should().Contain(l => l.Contains("[wf:node.iamUser.response]") && l.Contains("HTTP 200"));
            lines.Should().Contain(l => l.Contains("[wf:node.iamUser.error]") && l.Contains("iam_bad_request"));
            lines.Should().ContainSingle(l => l.Contains("[wf:node.iamUser.finished]"))
                .Which.Should().Contain("1 succeeded, 1 failed");
            var all = _stageLog.All;
            foreach (var secret in new[] { Token, "pii-zz", "b-zz", "Annzz", "Leezz", "+1555000zz", "iam.test.local", "org1" })
                all.Should().NotContain(secret);
            foreach (var item in result.OutputItems)
            {
                item.Data.ToJson().Should().NotContain(Token).And.NotContain("iam.test.local");
            }
        }

        [Fact]
        public async Task ManyItems_LogTheFirst50_ThenOneNotLoggedLine_AndCountEveryInputItem()
        {
            for (var i = 0; i < 55; i++) _iam.Enqueue(HttpStatusCode.OK, """{"isSuccess":true}""");
            var inputs = Enumerable.Range(0, 55).Select(i => new BsonDocument("id", $"u{i}")).ToArray();

            var result = await Run(Params("deactivateUser", new BsonDocument("userId", "{{$json.id}}")), inputs);

            result.OutputItems.Should().HaveCount(55);
            var lines = _stageLog.Lines;
            lines.Count(l => l.Contains("[wf:node.iamUser.sending]")).Should().Be(50);
            lines.Should().ContainSingle(l => l.Contains("[wf:node.iamUser.notLogged]"));
            lines.Should().ContainSingle(l => l.Contains("[wf:node.iamUser.finished]")).Which.Should().Contain("55 succeeded, 0 failed");
            lines.Count(l => l.Contains("[wf:node.iamUser.token]")).Should().Be(1);
            _iam.MaxConcurrent.Should().Be(1);
        }

        [Fact]
        public async Task OutputParameters_AreTheSavedParameters()
        {
            _iam.Enqueue(HttpStatusCode.OK, """{"data":[],"totalCount":0}""");
            var parameters = Params("getUsers");
            var context = Context(parameters);

            var result = await Node().RunAsync(context);

            result.OutputItems.Single().Data.Parameters.Should().BeSameAs(parameters);
        }

        // ---- identity and registration (H2, H4, D11) ---------------------------------------------------

        [Fact]
        public void Identity_IsIamUserV2Only()
        {
            INodeExecutor node = Node();
            node.NodeType.Should().Be("iamUser");
            node.Version.Should().Be("v2");
            node.Versions.Should().Equal("v2");
        }

        [Fact]
        public void Registration_AddsTheExecutorOnce_AndANamedClientWith30sNoRedirectsAndNoLogging()
        {
            var services = new ServiceCollection();
            services.AddLogging();
            global::Workflow.DomainService.WorkflowExecutionServiceCollectionExtensions.AddWorkflowExecutionEngine(services);

            services.Where(d => d.ServiceType == typeof(INodeExecutor)).Select(d => d.ImplementationType)
                .Should().ContainSingle(t => t == typeof(ActionIamUserV2Node));

            using var provider = services.BuildServiceProvider();
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(ActionIamUserV2Node.HttpClientName)
                .Timeout.Should().Be(TimeSpan.FromSeconds(30));

            var handlers = new List<HttpMessageHandler>();
            HttpMessageHandler? handler = provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(ActionIamUserV2Node.HttpClientName);
            while (handler is not null)
            {
                handlers.Add(handler);
                handler = (handler as DelegatingHandler)?.InnerHandler;
            }
            handlers.OfType<SocketsHttpHandler>().Should().ContainSingle().Which.AllowAutoRedirect.Should().BeFalse();
            handlers.Should().NotContain(h => h is LoggingHttpMessageHandler || h is LoggingScopeHttpMessageHandler);
        }

        [Fact]
        public void PrimaryHandler_FollowsNoRedirect_AndKeepsNoCookies()
        {
            using var handler = ActionIamUserV2Node.CreatePrimaryHandler();
            handler.AllowAutoRedirect.Should().BeFalse();
            handler.UseCookies.Should().BeFalse();
        }

        // ---- stub IAM ---------------------------------------------------------------------------------

        private sealed record RecordedRequest(HttpMethod Method, string Uri, string? Authorization, string? BlocksKey, string? Body);

        private sealed class StubIam : HttpMessageHandler
        {
            private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();
            private int _inFlight;

            public List<RecordedRequest> Requests { get; } = new();
            public int MaxConcurrent { get; private set; }

            public void Enqueue(HttpStatusCode status, string body)
                => _responses.Enqueue(_ => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

            public void Enqueue(Func<HttpRequestMessage, HttpResponseMessage> respond) => _responses.Enqueue(respond);

            public void EnqueueHang() => _responses.Enqueue(_ => throw new HangException());

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                MaxConcurrent = Math.Max(MaxConcurrent, Interlocked.Increment(ref _inFlight));
                try
                {
                    var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
                    Requests.Add(new RecordedRequest(
                        request.Method,
                        request.RequestUri!.AbsoluteUri,
                        request.Headers.Authorization?.ToString(),
                        request.Headers.TryGetValues("x-blocks-key", out var keys) ? keys.Single() : null,
                        body));
                    var respond = _responses.Count > 0
                        ? _responses.Dequeue()
                        : _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
                    try
                    {
                        return respond(request);
                    }
                    catch (HangException)
                    {
                        await Task.Delay(Timeout.Infinite, cancellationToken);
                        throw;
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref _inFlight);
                }
            }
        }

        private sealed class HangException : Exception;

        /// <summary>A body that never arrives until the read is cancelled.</summary>
        private sealed class HangingStream : MemoryStream
        {
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return 0;
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
                => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        /// <summary>A body whose connection drops mid-read.</summary>
        private sealed class FailingStream : MemoryStream
        {
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
                => ValueTask.FromException<int>(new IOException("connection reset"));

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
                => Task.FromException<int>(new IOException("connection reset"));
        }
    }
}
