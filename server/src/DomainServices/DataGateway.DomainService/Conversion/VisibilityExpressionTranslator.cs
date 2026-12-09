using System.Globalization;
using MongoDB.Bson;

namespace DataGateway.DomainService.Conversion;

/// <summary>
/// Turns a visibility filter V (a MongoDB query document, see <see cref="Helpers.ColumnRulePlan.VisibilityOf"/>) into an
/// aggregation expression that is true on exactly the rows <c>find(V)</c> returns (spec #312 §6.3), so a sort key can
/// use the real value where V holds and null elsewhere.
/// <para>
/// Reproduces MongoDB's query semantics: an equality also matches an array holding the value, and a dotted path goes
/// through arrays of documents; null matches a missing field; a comparison only matches values of the operand's type
/// bracket; <c>$regex</c> only matches strings; <c>$ne</c>, <c>$nin</c>, <c>$not</c> and <c>$nor</c> negate the
/// array-aware match. Only aggregation operators of MongoDB 4.4 are emitted (<see cref="Mongo44ExpressionOperators"/>),
/// because tenants' data sources run unknown versions. Every constant is wrapped in <c>$literal</c>, so a value that
/// starts with <c>$</c> is never read as a field path.
/// </para>
/// <para>
/// Anything it cannot reproduce exactly returns null ("not translatable"), and the caller refuses the path: an operator
/// outside the supported list (geo, <c>$where</c>, <c>$text</c>, <c>$elemMatch</c>, <c>$mod</c>, <c>$type</c>, ...), an
/// operand that is a document, an array or an unsupported type, a comparison with null, a regex that is not a string or
/// has options other than <c>imsx</c>, a numeric path segment, and on a dotted path a test that a missing field can pass
/// (null, <c>$exists</c>), whose result differs between MongoDB versions when the path goes through an array.
/// </para>
/// </summary>
public static class VisibilityExpressionTranslator
{
    private const string Cond = "$cond";
    private const string And = "$and";
    private const string Or = "$or";
    private const string Not = "$not";
    private const string Eq = "$eq";
    private const string In = "$in";
    private const string IsArray = "$isArray";
    private const string Type = "$type";
    private const string Literal = "$literal";
    private const string Regex = "$regex";
    private const string Options = "$options";
    private const string Object = "object";

    /// <summary>
    /// The expression operators of MongoDB 4.4. Translator output uses only these, and a <c>$expr</c> copied from V must
    /// too; newer ones (<c>$getField</c>, <c>$setField</c>, ...) make V not translatable.
    /// </summary>
    internal static readonly IReadOnlySet<string> Mongo44ExpressionOperators = new HashSet<string>(StringComparer.Ordinal)
    {
        "$abs", "$acos", "$acosh", "$add", "$allElementsTrue", "$and", "$anyElementTrue", "$arrayElemAt", "$arrayToObject",
        "$asin", "$asinh", "$atan", "$atan2", "$atanh", "$binarySize", "$bsonSize", "$ceil", "$cmp", "$concat",
        "$concatArrays", "$cond", "$convert", "$cos", "$cosh", "$dateFromParts", "$dateFromString", "$dateToParts",
        "$dateToString", "$dayOfMonth", "$dayOfWeek", "$dayOfYear", "$degreesToRadians", "$divide", "$eq", "$exp",
        "$filter", "$first", "$floor", "$gt", "$gte", "$hour", "$ifNull", "$in", "$indexOfArray", "$indexOfBytes",
        "$indexOfCP", "$isArray", "$isNumber", "$isoDayOfWeek", "$isoWeek", "$isoWeekYear", "$last", "$let", "$literal",
        "$ln", "$log", "$log10", "$lt", "$lte", "$ltrim", "$map", "$max", "$mergeObjects", "$meta", "$millisecond",
        "$min", "$minute", "$mod", "$month", "$multiply", "$ne", "$not", "$objectToArray", "$or", "$pow",
        "$radiansToDegrees", "$range", "$reduce", "$regexFind", "$regexFindAll", "$regexMatch", "$replaceAll",
        "$replaceOne", "$reverseArray", "$round", "$rtrim", "$second", "$setDifference", "$setEquals",
        "$setIntersection", "$setIsSubset", "$setUnion", "$sin", "$sinh", "$size", "$slice", "$split", "$sqrt",
        "$strcasecmp", "$strLenBytes", "$strLenCP", "$substr", "$substrBytes", "$substrCP", "$subtract", "$switch",
        "$tan", "$tanh", "$toBool", "$toDate", "$toDecimal", "$toDouble", "$toInt", "$toLong", "$toLower",
        "$toObjectId", "$toString", "$toUpper", "$trim", "$trunc", "$type", "$week", "$year", "$zip",
    };

    /// <summary>The system variables of MongoDB 4.4 a copied <c>$expr</c> may use.</summary>
    private static readonly HashSet<string> Mongo44SystemVariables = new(StringComparer.Ordinal)
    {
        "ROOT", "CURRENT", "REMOVE", "NOW", "CLUSTER_TIME",
    };

    /// <summary>A path the leaf test is applied to: the field's value on a top-level path, a variable inside a traversal.</summary>
    private delegate BsonValue LeafTest(BsonValue value);

    /// <summary>
    /// The expression that is true on exactly the rows <c>find(<paramref name="visibility"/>)</c> returns, or null when
    /// V cannot be translated exactly. The constants SPEC1 builds (<c>{_id: {$exists: true|false}}</c>) become
    /// <c>true</c> / <c>false</c>.
    /// </summary>
    public static BsonValue? Translate(BsonDocument visibility)
    {
        ArgumentNullException.ThrowIfNull(visibility);
        return Document(visibility);
    }

    private static BsonValue? Document(BsonDocument filter)
    {
        if (filter.ElementCount == 0)
            return BsonBoolean.True;

        var parts = new List<BsonValue>();
        foreach (var element in filter)
        {
            var part = element.Name switch
            {
                And => Logical(element.Value, And),
                Or => Logical(element.Value, Or),
                "$nor" => Logical(element.Value, Or) is { } any ? Negate(any) : null,
                "$expr" => Expression(element.Value),
                _ when element.Name.StartsWith('$') => null,
                _ => Field(element.Name, element.Value),
            };
            if (part is null)
                return null;
            parts.Add(part);
        }
        return parts.Count == 1 ? parts[0] : new BsonDocument(And, new BsonArray(parts));
    }

    /// <summary><c>$and</c> / <c>$or</c> over a non-empty array of filters (MongoDB refuses an empty one).</summary>
    private static BsonDocument? Logical(BsonValue clauses, string op)
    {
        if (clauses is not BsonArray { Count: > 0 } array)
            return null;
        var parts = new BsonArray();
        foreach (var clause in array)
        {
            if (clause is not BsonDocument document || Document(document) is not { } part)
                return null;
            parts.Add(part);
        }
        return new BsonDocument(op, parts);
    }

    /// <summary>A <c>$expr</c> is already an expression: copied as it is when it keeps to MongoDB 4.4.</summary>
    private static BsonValue? Expression(BsonValue expression) =>
        KeepsTo44(expression) ? expression.DeepClone() : null;

    private static bool KeepsTo44(BsonValue value) => value switch
    {
        BsonDocument document => document.All(e =>
            (!e.Name.StartsWith('$') || Mongo44ExpressionOperators.Contains(e.Name)) && KeepsTo44(e.Value)),
        BsonArray array => array.All(KeepsTo44),
        BsonString { Value: var text } when text.Length > 2 && text.StartsWith("$$", StringComparison.Ordinal) =>
            !char.IsUpper(text, 2) || Mongo44SystemVariables.Contains(text[2..].Split('.')[0]),
        _ => true,
    };

    /// <summary>One <c>{ path: condition }</c> element of a filter.</summary>
    private static BsonValue? Field(string path, BsonValue condition)
    {
        var segments = path.Split('.');
        if (segments.Any(s => s.Length == 0 || s.StartsWith('$') || s.All(char.IsAsciiDigit)))
            return null;

        // SPEC1's constants: always true / always false.
        if (path == "_id" && condition is BsonDocument { ElementCount: 1 } constant
                          && constant.GetElement(0) is { Name: "$exists", Value: BsonBoolean exists })
            return exists.Value;

        var dotted = segments.Length > 1;
        switch (condition)
        {
            case BsonDocument { ElementCount: > 0 } operators when operators.GetElement(0).Name.StartsWith('$'):
                return Operators(segments, operators, dotted);
            case BsonDocument:
                // Equality with an embedded document compares field order too; not reproduced.
                return null;
            case BsonRegularExpression regex:
                return RegexTest(segments, regex.Pattern, regex.Options);
            default:
                return Equal(segments, condition, dotted);
        }
    }

    /// <summary>An operator document (<c>{ $gt: 1, $lt: 5 }</c>): every operator holds, each judged on its own.</summary>
    private static BsonValue? Operators(string[] segments, BsonDocument operators, bool dotted)
    {
        if (operators.Any(e => !e.Name.StartsWith('$')))
            return null;

        var parts = new List<BsonValue>();
        foreach (var element in operators)
        {
            BsonValue? part;
            switch (element.Name)
            {
                case Options:
                    // Read with $regex; alone it is a MongoDB error.
                    if (!operators.Contains(Regex))
                        return null;
                    continue;
                case Regex:
                    part = RegexOperator(segments, element.Value, operators.GetValue(Options, BsonNull.Value));
                    break;
                default:
                    part = Operator(segments, element.Name, element.Value, dotted);
                    break;
            }
            if (part is null)
                return null;
            parts.Add(part);
        }
        return parts.Count == 1 ? parts[0] : new BsonDocument(And, new BsonArray(parts));
    }

    private static BsonValue? Operator(string[] segments, string op, BsonValue operand, bool dotted) => op switch
    {
        "$eq" when operand is not BsonRegularExpression => Equal(segments, operand, dotted),
        "$ne" when operand is not BsonRegularExpression => Equal(segments, operand, dotted) is { } equal ? Negate(equal) : null,
        "$in" => AnyOf(segments, operand, dotted),
        "$nin" => AnyOf(segments, operand, dotted) is { } any ? Negate(any) : null,
        "$gt" or "$gte" or "$lt" or "$lte" => Compare(segments, op, operand),
        "$not" => NotOperator(segments, operand, dotted),
        "$exists" when !dotted && IsBooleanLike(operand, out var exists) => Exists(segments[0], exists),
        "$size" => Size(segments, operand),
        "$all" => All(segments, operand, dotted),
        _ => null,
    };

    /// <summary><c>$not</c> negates an operator document or a regex on the same path.</summary>
    private static BsonDocument? NotOperator(string[] segments, BsonValue operand, bool dotted)
    {
        BsonValue? inner = operand switch
        {
            BsonRegularExpression regex => RegexTest(segments, regex.Pattern, regex.Options),
            BsonDocument { ElementCount: > 0 } operators => Operators(segments, operators, dotted),
            _ => null,
        };
        return inner is null ? null : Negate(inner);
    }

    /// <summary>
    /// Array-aware equality: the value equals the operand, or is an array holding it. Null also matches a missing
    /// field (top-level paths only).
    /// </summary>
    private static BsonValue? Equal(string[] segments, BsonValue operand, bool dotted)
    {
        if (operand.IsBsonNull)
            return dotted ? null : NullTest(Path(segments[0]));
        if (!IsSupportedScalar(operand))
            return null;

        var constant = Lit(operand);
        return AnyLeaf(segments, leaf => IfArray(leaf,
            new BsonDocument(In, new BsonArray { constant, leaf }),
            new BsonDocument(Eq, new BsonArray { leaf, constant })));
    }

    /// <summary><c>$in</c>: any of the values (regexes inside <c>$in</c> are not reproduced).</summary>
    private static BsonValue? AnyOf(string[] segments, BsonValue operand, bool dotted)
    {
        if (operand is not BsonArray values)
            return null;
        if (values.Count == 0)
            return BsonBoolean.False;

        var parts = new BsonArray();
        foreach (var value in values)
        {
            if (value is BsonRegularExpression || Equal(segments, value, dotted) is not { } part)
                return null;
            parts.Add(part);
        }
        return parts.Count == 1 ? parts[0] : new BsonDocument(Or, parts);
    }

    /// <summary><c>$all</c>: each value matches (array-aware); MongoDB's empty <c>$all</c> matches nothing.</summary>
    private static BsonValue? All(string[] segments, BsonValue operand, bool dotted)
    {
        if (operand is not BsonArray values)
            return null;
        if (values.Count == 0)
            return BsonBoolean.False;

        var parts = new BsonArray();
        foreach (var value in values)
        {
            if (value is BsonRegularExpression || Equal(segments, value, dotted) is not { } part)
                return null;
            parts.Add(part);
        }
        return parts.Count == 1 ? parts[0] : new BsonDocument(And, parts);
    }

    /// <summary>
    /// <c>$gt</c> / <c>$gte</c> / <c>$lt</c> / <c>$lte</c> with a scalar of a supported type: only values of the same
    /// type bracket compare (numbers together), the value itself or any element of an array value.
    /// </summary>
    private static BsonValue? Compare(string[] segments, string op, BsonValue operand)
    {
        if (operand.IsBsonNull || !IsSupportedScalar(operand) || IsNaN(operand))
            return null;

        var constant = Lit(operand);
        BsonValue Test(BsonValue value) => new BsonDocument(And, new BsonArray
        {
            SameBracket(value, operand.BsonType),
            new BsonDocument(op, new BsonArray { value, constant }),
        });
        return AnyLeaf(segments, leaf => IfArray(leaf, AnyElement(leaf, Test), Test(leaf)));
    }

    private static BsonValue? RegexOperator(string[] segments, BsonValue pattern, BsonValue options) =>
        (pattern, options) switch
        {
            (BsonString text, BsonNull) => RegexTest(segments, text.Value, ""),
            (BsonString text, BsonString flags) => RegexTest(segments, text.Value, flags.Value),
            (BsonRegularExpression regex, BsonNull) => RegexTest(segments, regex.Pattern, regex.Options),
            _ => null,
        };

    /// <summary>A regex matches a string value, or any string element of an array value.</summary>
    private static BsonValue? RegexTest(string[] segments, string pattern, string options)
    {
        if (options.Any(c => c is not ('i' or 'm' or 's' or 'x')))
            return null;

        BsonValue Test(BsonValue value) => new BsonDocument(Cond, new BsonArray
        {
            IsType(value, "string"),
            new BsonDocument("$regexMatch", new BsonDocument
            {
                { "input", value },
                { "regex", Lit(new BsonString(pattern)) },
                { "options", Lit(new BsonString(options)) },
            }),
            BsonBoolean.False,
        });
        return AnyLeaf(segments, leaf => IfArray(leaf, AnyElement(leaf, Test), Test(leaf)));
    }

    /// <summary><c>$size</c>: the value is an array of exactly that many elements.</summary>
    private static BsonValue? Size(string[] segments, BsonValue operand)
    {
        if (!operand.IsNumeric)
            return null;
        var size = operand.ToDouble();
        if (size < 0 || size != Math.Floor(size) || size > int.MaxValue)
            return null;

        var count = (int)size;
        return AnyLeaf(segments, leaf => IfArray(leaf,
            new BsonDocument(Eq, new BsonArray { new BsonDocument("$size", leaf), count }),
            BsonBoolean.False));
    }

    /// <summary><c>$exists</c> on a top-level field: present (null included) or missing.</summary>
    private static BsonDocument Exists(string field, bool exists) =>
        new(exists ? "$ne" : Eq, new BsonArray { new BsonDocument(Type, Path(field)), "missing" });

    /// <summary>Null matches a missing or null value, or an array holding null.</summary>
    private static BsonDocument NullTest(BsonValue value) => IfArray(value,
        new BsonDocument(In, new BsonArray { BsonNull.Value, value }),
        new BsonDocument(Eq, new BsonArray { new BsonDocument("$ifNull", new BsonArray { value, BsonNull.Value }), BsonNull.Value }));

    /// <summary>
    /// <paramref name="test"/> on the value the path reaches. A dotted path goes through documents and, where a segment
    /// holds an array, through each of its documents (any one matching is enough); a path that ends early (a scalar
    /// on the way, a missing field) reaches nothing, which every test allowed there treats as no match.
    /// </summary>
    private static BsonValue AnyLeaf(string[] segments, LeafTest test) =>
        segments.Length == 1 ? test(Path(segments[0])) : Traverse(Path(segments[0]), segments, 1, test);

    private static BsonDocument Traverse(BsonValue value, string[] segments, int next, LeafTest test)
    {
        var current = "$$t" + next.ToString(CultureInfo.InvariantCulture);
        var element = "$$u" + next.ToString(CultureInfo.InvariantCulture);
        var segment = segments[next];
        BsonValue Inner(string variable) => next + 1 == segments.Length
            ? test($"{variable}.{segment}")
            : Traverse($"{variable}.{segment}", segments, next + 1, test);

        var body = IfArray(current,
            new BsonDocument("$anyElementTrue", new BsonArray
            {
                new BsonDocument("$map", new BsonDocument
                {
                    { "input", current },
                    { "as", element[2..] },
                    { "in", new BsonDocument(Cond, new BsonArray { IsType(element, Object), Inner(element), BsonBoolean.False }) },
                }),
            }),
            new BsonDocument(Cond, new BsonArray { IsType(current, Object), Inner(current), BsonBoolean.False }));
        return new BsonDocument("$let", new BsonDocument
        {
            { "vars", new BsonDocument(current[2..], value) },
            { "in", body },
        });
    }

    /// <summary>True when any element of the array <paramref name="array"/> passes <paramref name="test"/>.</summary>
    private static BsonDocument AnyElement(BsonValue array, LeafTest test) =>
        new("$anyElementTrue", new BsonArray
        {
            new BsonDocument("$map", new BsonDocument
            {
                { "input", array },
                { "as", "e" },
                { "in", test("$$e") },
            }),
        });

    private static BsonDocument IfArray(BsonValue value, BsonValue whenArray, BsonValue otherwise) =>
        new(Cond, new BsonArray { new BsonDocument(IsArray, value), whenArray, otherwise });

    private static BsonDocument IsType(BsonValue value, string type) =>
        new(Eq, new BsonArray { new BsonDocument(Type, value), type });

    /// <summary>The type-bracket test of a comparison: numbers compare with numbers, strings with strings, and so on.</summary>
    /// <summary>
    /// The value is in the operand's type bracket. A query comparison never matches NaN (it sorts below every number in
    /// an expression), so NaN is left out of the number bracket.
    /// </summary>
    private static BsonDocument SameBracket(BsonValue value, BsonType operandType) => operandType switch
    {
        BsonType.Int32 or BsonType.Int64 or BsonType.Double or BsonType.Decimal128 => new BsonDocument(And, new BsonArray
        {
            new BsonDocument("$isNumber", value),
            new BsonDocument("$ne", new BsonArray { value, Lit(new BsonDouble(double.NaN)) }),
        }),
        BsonType.String => IsType(value, "string"),
        BsonType.Boolean => IsType(value, "bool"),
        BsonType.DateTime => IsType(value, "date"),
        _ => IsType(value, "objectId"),
    };

    private static bool IsNaN(BsonValue value) => value switch
    {
        BsonDouble number => double.IsNaN(number.Value),
        BsonDecimal128 number => Decimal128.IsNaN(number.Value),
        _ => false,
    };

    /// <summary>
    /// Spec #312 (309-D4, C1): whether <paramref name="filter"/> can match a row on a test of a field that is missing or
    /// null there: <c>{ f: null }</c>, <c>$ne</c>, <c>$nin</c>, <c>$not</c>, <c>$nor</c>, <c>$exists</c> (other than on
    /// <c>_id</c>), or a null among <c>$in</c> / <c>$all</c> / <c>$eq</c> operands. The row masker never counts such a
    /// comparison as holding, so a sort key built from that filter could use a value the response hides. Unknown
    /// shapes count as true (fail closed).
    /// </summary>
    public static bool CanMatchAMissingOrNullOperand(BsonDocument filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        foreach (var element in filter)
        {
            var unsafeElement = element.Name switch
            {
                And or Or => element.Value is not BsonArray parts
                    || parts.Any(part => part is not BsonDocument document || CanMatchAMissingOrNullOperand(document)),
                "$expr" => false,
                _ when element.Name.StartsWith('$') => true,
                _ => FieldCanMatchAMissingOrNull(element.Name, element.Value),
            };
            if (unsafeElement)
                return true;
        }
        return false;
    }

    private static bool FieldCanMatchAMissingOrNull(string field, BsonValue condition)
    {
        if (condition.IsBsonNull)
            return true;
        if (condition is BsonArray values)
            return values.Any(value => value.IsBsonNull);
        if (condition is not BsonDocument operators || operators.ElementCount == 0 || !operators.GetElement(0).Name.StartsWith('$'))
            return false;

        foreach (var op in operators)
        {
            var unsafeOperator = op.Name switch
            {
                "$ne" or "$nin" or Not => true,
                "$exists" => field != "_id",
                Eq => op.Value.IsBsonNull,
                In or "$all" => op.Value is not BsonArray list || list.Any(value => value.IsBsonNull),
                _ => false,
            };
            if (unsafeOperator)
                return true;
        }
        return false;
    }

    private static bool IsSupportedScalar(BsonValue value) => value.BsonType is
        BsonType.String or BsonType.Int32 or BsonType.Int64 or BsonType.Double or BsonType.Decimal128
        or BsonType.Boolean or BsonType.DateTime or BsonType.ObjectId;

    private static bool IsBooleanLike(BsonValue value, out bool result)
    {
        switch (value)
        {
            case BsonBoolean boolean:
                result = boolean.Value;
                return true;
            case { IsNumeric: true }:
                result = value.ToDouble() != 0;
                return true;
            default:
                result = false;
                return false;
        }
    }

    private static BsonDocument Negate(BsonValue condition) => new(Not, new BsonArray { condition });

    private static BsonString Path(string field) => new("$" + field);

    private static BsonDocument Lit(BsonValue value) => new(Literal, value);
}
