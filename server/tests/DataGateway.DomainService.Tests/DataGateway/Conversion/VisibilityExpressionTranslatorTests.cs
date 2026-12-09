using Blocks.Genesis.DataAccess.Evaluation;
using DataGateway.DomainService.Conversion;
using DataGateway.DomainService.Tests.Infrastructure;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace DataGateway.DomainService.Tests.Conversion;

/// <summary>
/// Spec #312 §6.3, H9, C2, C7: the translation of a visibility filter V into an aggregation expression. For every V in
/// the corpus and every fixture row, the expression must give the answer MongoDB's <c>find(V)</c> gives (and the
/// in-memory <see cref="BsonFilterMatcher"/>, where it implements the operator); anything the translator cannot
/// reproduce exactly is "not translatable"; and its output uses MongoDB 4.4 operators only.
/// </summary>
[Collection("Mongo")]
public class VisibilityExpressionTranslatorTests
{
    private readonly MongoFixture _fixture;

    public VisibilityExpressionTranslatorTests(MongoFixture fixture) => _fixture = fixture;

    /// <summary>
    /// The expression operators of MongoDB 4.4 (the spec's floor, A5), written out here on their own so the test does
    /// not trust the translator's list.
    /// </summary>
    private static readonly HashSet<string> Mongo44 = new(StringComparer.Ordinal)
    {
        "$abs", "$add", "$allElementsTrue", "$and", "$anyElementTrue", "$arrayElemAt", "$ceil", "$cmp", "$concat",
        "$concatArrays", "$cond", "$divide", "$eq", "$filter", "$first", "$floor", "$gt", "$gte", "$ifNull", "$in",
        "$indexOfArray", "$isArray", "$isNumber", "$last", "$let", "$literal", "$lt", "$lte", "$map", "$max", "$min",
        "$mod", "$multiply", "$ne", "$not", "$or", "$reduce", "$regexMatch", "$setDifference", "$setEquals",
        "$setIntersection", "$setIsSubset", "$setUnion", "$size", "$slice", "$strcasecmp", "$subtract", "$switch",
        "$toLower", "$toString", "$toUpper", "$type",
    };

    /// <summary>Rows with missing, null, arrays (of scalars, of documents, nested), mixed types and nested documents.</summary>
    private static List<BsonDocument> Rows() =>
    [
        BsonDocument.Parse("""{ _id: "r1", S: "Live", N: 10, Tags: ["a", "b"], D: { z: "x" }, A: [{ b: 1 }, { b: "x" }], Owner: "u1", Manager: "u1", Roles: ["dept-a"] }"""),
        BsonDocument.Parse("""{ _id: "r2", S: "Draft", N: 10.0, Tags: [], D: { z: null }, A: [{ c: 1 }], Owner: "u1", Manager: "u2", Roles: "dept-a" }"""),
        BsonDocument.Parse("""{ _id: "r3", S: null, N: "10", Tags: ["A", null], D: "scalar", A: [1, 2], Owner: "u2", Manager: null }"""),
        BsonDocument.Parse("""{ _id: "r4", N: { $numberLong: "5" }, Tags: "a", A: { b: 1 }, Owner: "u3" }"""),
        BsonDocument.Parse("""{ _id: "r5", S: ["Live", "x"], N: [1, 20], Tags: [["a"]], D: { z: ["x", "y"] }, A: [[{ b: 1 }]], Owner: "u1", Manager: "u1", Roles: ["dept-b", "dept-a"] }"""),
        BsonDocument.Parse("""{ _id: "r6", S: 5, N: true, Tags: null, D: {}, A: [], Owner: null }"""),
        BsonDocument.Parse("""{ _id: "r7", S: "$Secret", N: { $date: "2026-01-01T00:00:00Z" }, Tags: ["b"], D: { z: { y: 1 } }, A: [{ b: [1, 3] }, { b: 2 }], Owner: "u4", Manager: "u4" }"""),
        BsonDocument.Parse("""{ _id: "r8", S: "live", N: { $numberDecimal: "10" }, Tags: ["a", "a"], D: [{ z: "x" }], A: [{ b: null }], Secret: "s" }"""),
        // NaN: a query comparison never matches it, an expression sorts it below every number.
        new BsonDocument { { "_id", "r9" }, { "S", "Live" }, { "N", double.NaN } },
        new BsonDocument { { "_id", "r10" }, { "N", new BsonArray { new BsonDecimal128(Decimal128.QNaN), 3 } } },
    ];

    /// <summary>Every supported operator, the semantics edge cases, the constants, and the shapes SPEC1 builds.</summary>
    public static TheoryData<string> Translatable => new()
    {
        """{ S: "Live" }""",
        """{ S: { $eq: "Live" } }""",
        """{ S: null }""",
        """{ S: { $eq: null } }""",
        """{ S: { $ne: "Live" } }""",
        """{ S: { $ne: null } }""",
        """{ S: { $in: ["Live", null] } }""",
        """{ S: { $in: [] } }""",
        """{ S: { $nin: ["Live", "Draft"] } }""",
        """{ S: "$Secret" }""",
        """{ N: 10 }""",
        """{ N: { $gt: 5 } }""",
        """{ N: { $gte: 10 } }""",
        """{ N: { $lt: 10 } }""",
        """{ N: { $lte: 10.0 } }""",
        """{ N: { $gt: 5, $lt: 15 } }""",
        """{ N: { $lt: 15 } }""",
        """{ N: { $gte: -1000 } }""",
        """{ N: { $lte: 3 } }""",
        """{ N: NaN }""",
        """{ N: { $in: [NaN, 5] } }""",
        """{ N: { $ne: NaN } }""",
        """{ N: { $lt: "5" } }""",
        """{ N: { $gt: "1" } }""",
        """{ N: { $gte: { $date: "2025-01-01T00:00:00Z" } } }""",
        """{ N: { $gt: false } }""",
        """{ S: { $gte: "M" } }""",
        """{ S: { $regularExpression: { pattern: "iv", options: "" } } }""",
        """{ S: { $not: { $regularExpression: { pattern: "^L", options: "" } } } }""",
        """{ N: { $not: { $gt: 5 } } }""",
        """{ S: { $exists: true } }""",
        """{ S: { $exists: false } }""",
        """{ S: { $exists: 1 } }""",
        """{ Tags: { $size: 2 } }""",
        """{ Tags: { $size: 0 } }""",
        """{ Tags: { $all: ["a", "b"] } }""",
        """{ Tags: { $all: ["a"] } }""",
        """{ Tags: { $all: [] } }""",
        """{ Tags: "a" }""",
        """{ Tags: null }""",
        """{ Tags: { $ne: "a" } }""",
        """{ $and: [{ S: "Live" }, { N: 10 }] }""",
        """{ S: "Live", Owner: "u1" }""",
        """{ $or: [{ S: "Live" }, { $and: [{ Owner: "u1" }, { N: { $gte: 10 } }] }] }""",
        """{ $nor: [{ S: "Live" }, { Owner: null }] }""",
        """{ $nor: [{ $and: [{ Owner: "u1" }, { $nor: [{ S: "Draft" }] }] }] }""",
        """{ $expr: { $eq: ["$Owner", "$Manager"] } }""",
        """{ $expr: { $ne: ["$Owner", "$Manager"] } }""",
        """{ $expr: { $gt: [{ $size: { $setIntersection: [["dept-a", "hr"], { $cond: [{ $isArray: "$Roles" }, "$Roles", { $cond: [{ $eq: ["$Roles", null] }, [], ["$Roles"]] }] }] } }, 0] } }""",
        """{ $expr: { $setIsSubset: [{ $cond: [{ $isArray: "$Roles" }, "$Roles", { $cond: [{ $eq: ["$Roles", null] }, [], ["$Roles"]] }] }, ["dept-a", "hr"]] } }""",
        """{ $expr: "$Secret" }""",
        """{ "D.z": "x" }""",
        """{ "D.z": { $ne: "x" } }""",
        """{ "D.z.y": 1 }""",
        """{ "A.b": 1 }""",
        """{ "A.b": { $ne: 1 } }""",
        """{ "A.b": { $gt: 1 } }""",
        """{ "A.b": { $in: [2, "x"] } }""",
        """{ "A.b": { $nin: [1] } }""",
        """{ "A.b": { $size: 2 } }""",
        """{ "A.b": { $all: [1, 3] } }""",
        """{ "A.b": { $not: { $gte: 2 } } }""",
        """{ _id: { $exists: true } }""",
        """{ _id: { $exists: false } }""",
        """{ _id: "r1" }""",
        """{}""",
    };

    /// <summary>Operators and shapes outside §6.3, or whose result differs between MongoDB versions: refused.</summary>
    public static TheoryData<string> NotTranslatable => new()
    {
        """{ S: { $elemMatch: { $eq: "Live" } } }""",
        """{ $where: "this.S == 'Live'" }""",
        """{ $text: { $search: "Live" } }""",
        """{ $jsonSchema: { required: ["S"] } }""",
        """{ $comment: "x" }""",
        """{ N: { $mod: [2, 0] } }""",
        """{ S: { $type: "string" } }""",
        """{ Loc: { $geoWithin: { $centerSphere: [[0, 0], 1] } } }""",
        """{ Loc: { $near: { $geometry: { type: "Point", coordinates: [0, 0] } } } }""",
        """{ S: { $gt: null } }""",
        """{ S: { $lte: null } }""",
        """{ S: { $options: "i" } }""",
        """{ S: { x: 1 } }""",
        """{ S: {} }""",
        """{ S: ["a"] }""",
        """{ S: { $in: [["a"]] } }""",
        """{ S: { $in: [{ $regularExpression: { pattern: "a", options: "" } }] } }""",
        """{ S: { $in: "a" } }""",
        """{ S: { $eq: { $regularExpression: { pattern: "a", options: "" } } } }""",
        """{ S: { $gt: ["a"] } }""",
        """{ S: { $gt: { $binary: { base64: "AA==", subType: "00" } } } }""",
        """{ S: { $eq: { $timestamp: { t: 1, i: 1 } } } }""",
        """{ S: { $not: {} } }""",
        """{ S: { $not: "x" } }""",
        """{ S: { $exists: "yes" } }""",
        """{ S: { $size: -1 } }""",
        """{ S: { $size: 1.5 } }""",
        """{ S: { $all: [{ $elemMatch: { a: 1 } }] } }""",
        """{ S: { $gt: 1, x: 1 } }""",
        """{ "A.0": 1 }""",
        """{ "A..b": 1 }""",
        """{ "A.$b": 1 }""",
        """{ "A.b": null }""",
        """{ "A.b": { $in: [1, null] } }""",
        """{ "A.b": { $exists: true } }""",
        """{ $and: [] }""",
        """{ $or: "x" }""",
        """{ $nor: [1] }""",
        """{ $and: [{ S: { $elemMatch: {} } }] }""",
        """{ $expr: { $getField: "S" } }""",
        """{ $expr: { $eq: [{ $setField: { field: "a", input: "$$ROOT", value: 1 } }, null] } }""",
        """{ $expr: { $eq: ["$Owner", "$$USER_ROLES"] } }""",
        // A comparison with NaN: only NaN itself passes $gte / $lte, which the translation does not reproduce.
        """{ N: { $gt: NaN } }""",
        """{ N: { $lte: NaN } }""",
        """{ N: { $gte: { $numberDecimal: "NaN" } } }""",
    };

    /// <summary>
    /// Spec #312 (309-D4, C1): the tests a missing or null value can pass. The masker never counts them as holding, so
    /// a sort key must not use an allow filter that has one.
    /// </summary>
    [Theory]
    [InlineData("""{ Owner: null }""", true)]
    [InlineData("""{ Owner: { $eq: null } }""", true)]
    [InlineData("""{ Owner: { $ne: "u1" } }""", true)]
    [InlineData("""{ Owner: { $ne: null } }""", true)]
    [InlineData("""{ Owner: { $nin: ["u1"] } }""", true)]
    [InlineData("""{ Owner: { $in: ["u1", null] } }""", true)]
    [InlineData("""{ Owner: { $all: [null] } }""", true)]
    [InlineData("""{ Owner: { $not: { $eq: "u1" } } }""", true)]
    [InlineData("""{ Owner: { $exists: false } }""", true)]
    [InlineData("""{ Owner: [null] }""", true)]
    [InlineData("""{ $nor: [{ Owner: "u1" }] }""", true)]
    [InlineData("""{ $or: [{ S: "Live" }, { Owner: { $ne: "u1" } }] }""", true)]
    [InlineData("""{ $and: [{ S: "Live" }, { $and: [{ Owner: null }] }] }""", true)]
    [InlineData("""{ $or: "x" }""", true)]
    [InlineData("""{ $where: "true" }""", true)]
    [InlineData("""{ Owner: "u1" }""", false)]
    [InlineData("""{ Owner: { $in: ["u1", "u2"] } }""", false)]
    [InlineData("""{ N: { $gt: 5, $lt: 15 } }""", false)]
    [InlineData("""{ _id: { $exists: true } }""", false)]
    [InlineData("""{ $or: [{ S: "Live" }, { Owner: "u1" }] }""", false)]
    [InlineData("""{ $expr: { $setIsSubset: [["a"], "$Roles"] } }""", false)]
    [InlineData("""{ D: { z: null } }""", false)]
    [InlineData("{}", false)]
    public void CanMatchAMissingOrNullOperand_FindsTheTestsTheMaskerTreatsDifferently(string filterJson, bool expected) =>
        VisibilityExpressionTranslator.CanMatchAMissingOrNullOperand(BsonDocument.Parse(filterJson)).Should().Be(expected, filterJson);

    [Theory]
    [MemberData(nameof(Translatable))]
    public async Task Translation_GivesTheAnswerOfFindOnEveryRow(string filterJson)
    {
        var visibility = BsonDocument.Parse(filterJson);
        var expression = VisibilityExpressionTranslator.Translate(visibility);
        expression.Should().NotBeNull(filterJson);

        var (found, translated) = await EvaluateAsync(visibility, expression!);

        translated.Should().BeEquivalentTo(found, "T({0}) = {1}", filterJson, expression);
    }

    /// <summary>
    /// The <c>$regex</c> operator as Genesis builds it (a string pattern with or without <c>$options</c>). Built in
    /// code: the JSON reader would turn <c>{ $regex, $options }</c> into a regular expression value.
    /// </summary>
    public static TheoryData<string, string?> RegexOperators => new()
    {
        { "^l", "i" },
        { "ive$", null },
        { "LIVE", "i" },
        { "^$", "i" },
        { "", null },
        { "a|x", "" },
    };

    [Theory]
    [MemberData(nameof(RegexOperators))]
    public async Task RegexOperator_GivesTheAnswerOfFindOnEveryRow(string pattern, string? options)
    {
        foreach (var field in new[] { "S", "Tags", "D.z", "A.b" })
        {
            var condition = new BsonDocument("$regex", pattern);
            if (options is not null)
                condition.Add("$options", options);
            foreach (var visibility in new[] { new BsonDocument(field, condition), new BsonDocument(field, new BsonDocument("$not", condition)) })
            {
                var expression = VisibilityExpressionTranslator.Translate(visibility);
                expression.Should().NotBeNull(visibility.ToString());

                var (found, translated) = await EvaluateAsync(visibility, expression!);

                translated.Should().BeEquivalentTo(found, "T({0}) = {1}", visibility, expression);
            }
        }
    }

    [Fact]
    public async Task RegexOperator_WithARegularExpressionValue_GivesTheAnswerOfFind()
    {
        var visibility = new BsonDocument("S", new BsonDocument("$regex", new BsonRegularExpression("^d", "i")));

        var (found, translated) = await EvaluateAsync(visibility, VisibilityExpressionTranslator.Translate(visibility)!);

        translated.Should().BeEquivalentTo(found).And.NotBeEmpty();
    }

    [Fact]
    public void RegexOperator_ThatIsNotAString_OrHasOtherOptions_IsNotTranslatable()
    {
        foreach (var condition in new[]
                 {
                     new BsonDocument("$regex", 100.0),
                     new BsonDocument("$regex", BsonNull.Value),
                     new BsonDocument { { "$regex", "x" }, { "$options", "g" } },
                     new BsonDocument { { "$regex", "x" }, { "$options", 1 } },
                     new BsonDocument { { "$regex", new BsonRegularExpression("x", "i") }, { "$options", "i" } },
                 })
        {
            VisibilityExpressionTranslator.Translate(new BsonDocument("S", condition)).Should().BeNull(condition.ToString());
        }
    }

    [Theory]
    [MemberData(nameof(NotTranslatable))]
    public void OutsideTheSupportedOperators_IsNotTranslatable(string filterJson) =>
        VisibilityExpressionTranslator.Translate(BsonDocument.Parse(filterJson)).Should().BeNull(filterJson);

    [Fact]
    public void TheConstantsOfSpec1_AreTrueAndFalse()
    {
        VisibilityExpressionTranslator.Translate(BsonDocument.Parse("""{ _id: { $exists: true } }""")).Should().Be(BsonBoolean.True);
        VisibilityExpressionTranslator.Translate(BsonDocument.Parse("""{ _id: { $exists: false } }""")).Should().Be(BsonBoolean.False);
    }

    [Fact]
    public void Constants_AreLiterals_SoAValueStartingWithADollarIsNeverAFieldPath()
    {
        var expression = VisibilityExpressionTranslator.Translate(BsonDocument.Parse("""{ S: "$Secret" }"""))!.ToJson();

        expression.Should().Contain("""{ "$literal" : "$Secret" }""");
        expression.Replace("""{ "$literal" : "$Secret" }""", "", StringComparison.Ordinal).Should().NotContain("$Secret");
    }

    [Fact]
    public void ExprContent_IsCopiedAsItIs()
    {
        var expr = BsonDocument.Parse("""{ $eq: ["$Owner", "$Manager"] }""");

        VisibilityExpressionTranslator.Translate(new BsonDocument("$expr", expr)).Should().Be(expr);
    }

    /// <summary>C7: every operator in every output of the corpus is a MongoDB 4.4 one; never <c>$getField</c> and later.</summary>
    [Fact]
    public void EveryOutput_UsesMongo44OperatorsOnly()
    {
        var operators = new HashSet<string>(StringComparer.Ordinal);
        foreach (var json in Translatable)
            Collect(VisibilityExpressionTranslator.Translate(BsonDocument.Parse(json))!, operators);

        operators.Should().NotBeEmpty();
        operators.Except(Mongo44).Should().BeEmpty();
        operators.Should().NotContain(["$getField", "$setField", "$unsetField"]);
    }

    /// <summary>C2 (three-way): the in-memory evaluator agrees with MongoDB and the translation on the rule shapes it supports.</summary>
    [Theory]
    [InlineData("""{ S: "Live" }""")]
    [InlineData("""{ S: null }""")]
    [InlineData("""{ S: { $ne: "Live" } }""")]
    [InlineData("""{ S: { $in: ["Live", "Draft"] } }""")]
    [InlineData("""{ S: { $nin: ["Live"] } }""")]
    [InlineData("""{ N: { $gt: 5 } }""")]
    [InlineData("""{ S: { $regularExpression: { pattern: "^l", options: "i" } } }""")]
    [InlineData("""{ S: { $not: { $regularExpression: { pattern: "Li", options: "i" } } } }""")]
    [InlineData("""{ $or: [{ S: "Live" }, { Owner: "u1" }] }""")]
    [InlineData("""{ $nor: [{ S: "Live" }] }""")]
    [InlineData("""{ $and: [{ Owner: "u1" }, { $nor: [{ S: "Draft" }] }] }""")]
    [InlineData("""{ $expr: { $eq: ["$Owner", "$Manager"] } }""")]
    [InlineData("""{ $expr: { $gt: [{ $size: { $setIntersection: [["dept-a", "hr"], { $cond: [{ $isArray: "$Roles" }, "$Roles", { $cond: [{ $eq: ["$Roles", null] }, [], ["$Roles"]] }] }] } }, 0] } }""")]
    public async Task InMemoryEvaluator_FindAndTranslation_Agree(string filterJson)
    {
        var visibility = BsonDocument.Parse(filterJson);

        var (found, translated) = await EvaluateAsync(visibility, VisibilityExpressionTranslator.Translate(visibility)!);
        var matched = Rows().Where(row => BsonFilterMatcher.Matches(row, visibility)).Select(row => row["_id"].AsString);

        translated.Should().BeEquivalentTo(found);
        matched.Should().BeEquivalentTo(found, filterJson);
    }

    /// <summary>The ids <c>find(V)</c> returns and the ids on which the expression is true, over <see cref="Rows"/>.</summary>
    private async Task<(List<string> Found, List<string> Translated)> EvaluateAsync(BsonDocument visibility, BsonValue expression)
    {
        var collection = _fixture.CreateDatabase().GetCollection<BsonDocument>("Rows");
        await collection.InsertManyAsync(Rows());

        var found = (await collection.Find(visibility).ToListAsync()).Select(d => d["_id"].AsString).ToList();
        var pipeline = new[]
        {
            new BsonDocument("$addFields", new BsonDocument("__v", new BsonDocument("$cond", new BsonArray { expression, true, false }))),
            new BsonDocument("$match", new BsonDocument("__v", true)),
        };
        var translated = (await collection.Aggregate<BsonDocument>(pipeline).ToListAsync()).Select(d => d["_id"].AsString).ToList();
        return (found, translated);
    }

    private static void Collect(BsonValue value, HashSet<string> operators)
    {
        switch (value)
        {
            case BsonDocument document:
                foreach (var element in document)
                {
                    if (element.Name.StartsWith('$'))
                        operators.Add(element.Name);
                    Collect(element.Value, operators);
                }
                break;
            case BsonArray array:
                foreach (var item in array)
                    Collect(item, operators);
                break;
        }
    }
}
