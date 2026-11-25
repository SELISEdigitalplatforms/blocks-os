import { describe, expect, it } from "vitest";
import type { ShapeField } from "@/modules/data/data-gateway/rest/entity-shape";
import type { ProblemSummary } from "@/modules/data/data-gateway/rest/problem-details";
import type { RecordFailure } from "@/modules/data/data-gateway/rest/record-api";
import {
  buildPatchBody,
  buildSelect,
  checkField,
  checkJsonField,
  jsonExample,
  describeLoadFailure,
  describeWriteFailure,
  diffChangedFields,
  fieldKind,
  mapProblemToFields,
  stripPii,
  toFormValues,
  toUtcInputValue,
  toWireDateTime,
  type FormValues,
  type Translate,
} from "@/modules/data/data-gateway/components/schema-data/record-form";

const f = (name: string, type: string, extra: Partial<ShapeField> = {}): ShapeField => ({
  name,
  type,
  isArray: false,
  isBase: false,
  ...extra,
});

const t: Translate = (key, params) => (params ? `${key} ${JSON.stringify(params)}` : key);

const NO_PII: ReadonlySet<string> = new Set();

const ADDRESS = f("Address", "AddressInput", {
  children: [
    f("Street", "String"),
    f("Geo", "GeoInput", { children: [f("Lat", "Float"), f("Lng", "Float")] }),
    f("Phones", "PhoneInput", { isArray: true, children: [f("Number", "String")] }),
  ],
});
const LINES = f("Lines", "LineInput", { isArray: true, children: [f("Qty", "Int")] });

describe("fieldKind", () => {
  it.each([
    ["String", "string"],
    ["Int", "int"],
    ["Float", "float"],
    ["Boolean", "boolean"],
    ["DateTime", "datetime"],
    ["Enum", "enum"],
    ["GeoJson", "json"],
    ["AddressInput", "json"],
  ])("gives %s the %s input", (type, kind) => {
    expect(fieldKind(f("X", type))).toBe(kind);
  });

  it("edits any array as JSON", () => {
    expect(fieldKind(f("X", "String", { isArray: true }))).toBe("json");
    expect(fieldKind(f("X", "Int", { isArray: true }))).toBe("json");
  });
});

describe("buildSelect and stripPii (C10, H18)", () => {
  it("C10/H18: selects the published names minus PII, in published order", () => {
    expect(buildSelect(["ItemId", "Title", "Secret", "Count"], new Set(["Secret"]))).toEqual([
      "ItemId",
      "Title",
      "Count",
    ]);
  });

  it("C10: drops every PII key from a record", () => {
    const record = { ItemId: "a1", Secret: "s3cr3t", Title: "x", Ssn: null };
    expect(stripPii(record, new Set(["Secret", "Ssn"]))).toEqual({ ItemId: "a1", Title: "x" });
    expect(record).toHaveProperty("Secret");
  });
});

describe("toUtcInputValue and toWireDateTime", () => {
  it.each([
    ["2024-05-01T10:30:15Z", "2024-05-01T10:30:15"],
    ["2024-05-01T10:30:15.123Z", "2024-05-01T10:30:15"],
    ["2024-05-01T10:30:00+02:00", "2024-05-01T08:30:00"],
    ["", ""],
    ["not a date", ""],
    [42, ""],
    [null, ""],
  ])("H16: shows %j in UTC as %j", (value, text) => {
    expect(toUtcInputValue(value)).toBe(text);
  });

  it.each([
    ["2024-05-01T10:30:15", "2024-05-01T10:30:15Z"],
    ["2024-05-01T10:30", "2024-05-01T10:30:00Z"],
    [" 2024-05-01T10:30:15.250 ", "2024-05-01T10:30:15Z"],
    ["2024-13-45T10:30", null],
    ["2024-05-01", null],
    ["nope", null],
  ])("H16: sends %j as %j", (text, wire) => {
    expect(toWireDateTime(text)).toBe(wire);
  });
});

describe("toFormValues (H4)", () => {
  const editable = [
    f("Title", "String"),
    f("Count", "Int"),
    f("Price", "Float"),
    f("Active", "Boolean"),
    f("Status", "Enum", { enumValues: ["Open", "Closed"] }),
    f("Due", "DateTime"),
    ADDRESS,
    f("Tags2", "String", { isArray: true }),
    f("Secret", "String"),
  ];

  it("H4/H13: prefills from the record with lossless numbers and pretty JSON", () => {
    const bodyText =
      '{"Title":"Old","Count":9007199254740993,"Price":1.50,"Active":false,"Status":"Open",' +
      '"Due":"2024-05-01T10:30:00+02:00","Address":{"Street":"x","Geo":{"Lat":12345678901234567890}},' +
      '"Tags2":["a","b"],"Secret":"s"}';
    const values = toFormValues(JSON.parse(bodyText), bodyText, editable, new Set(["Secret"]));
    expect(values).toEqual({
      Title: "Old",
      Count: "9007199254740993",
      Price: "1.50",
      Active: false,
      Status: "Open",
      Due: "2024-05-01T08:30:00",
      Address: '{\n  "Street": "x",\n  "Geo": {\n    "Lat": 12345678901234567890\n  }\n}',
      Tags2: '[\n  "a",\n  "b"\n]',
      Secret: "",
    });
  });

  it("H4: null and absent fields start empty", () => {
    const bodyText = '{"Title":null,"Count":null,"Address":null}';
    expect(toFormValues(JSON.parse(bodyText), bodyText, editable, NO_PII)).toEqual({
      Title: "",
      Count: "",
      Price: "",
      Active: undefined,
      Status: undefined,
      Due: "",
      Address: "",
      Tags2: "",
      Secret: "",
    });
  });

  it("C10: a PII field starts empty even when the record holds a value", () => {
    const bodyText = '{"Count":5,"Active":true}';
    const values = toFormValues(
      JSON.parse(bodyText),
      bodyText,
      editable,
      new Set(["Count", "Active"]),
    );
    expect(values.Count).toBe("");
    expect(values.Active).toBe("");
  });

  it("stringifies a non-string value of a String field and ignores wrong types elsewhere", () => {
    const bodyText = '{"Title":12,"Active":"yes","Status":3}';
    const values = toFormValues(JSON.parse(bodyText), bodyText, editable, NO_PII);
    expect(values.Title).toBe("12");
    expect(values.Active).toBeUndefined();
    expect(values.Status).toBeUndefined();
  });

  it("gives an empty value when the body text cannot be read losslessly", () => {
    const fields = [f("Count", "Int"), f("Meta", "MetaInput")];
    expect(toFormValues({ Count: 5, Meta: {} }, "not json", fields, NO_PII)).toEqual({
      Count: "",
      Meta: "",
    });
    expect(toFormValues({ Count: 5, Meta: {} }, "5", fields, NO_PII)).toEqual({
      Count: "",
      Meta: "",
    });
    expect(toFormValues({ Count: 5, Meta: {} }, '{"Other":1}', fields, NO_PII)).toEqual({
      Count: "",
      Meta: "",
    });
  });
});

describe("diffChangedFields (H6, C1)", () => {
  const diff = (
    field: ShapeField,
    initial: FormValues[string],
    current: FormValues[string],
    pii = NO_PII,
  ) => diffChangedFields([field], { [field.name]: initial }, { [field.name]: current }, pii);

  it("compares strings by exact text, including empty versus non-empty", () => {
    expect(diff(f("T", "String"), "a", "a")).toEqual([]);
    expect(diff(f("T", "String"), "a", "a ")).toEqual(["T"]);
    expect(diff(f("T", "String"), "a", "")).toEqual(["T"]);
    expect(diff(f("T", "String"), "", "a")).toEqual(["T"]);
  });

  it("compares numbers by token text", () => {
    expect(diff(f("N", "Int"), "9007199254740993", "9007199254740993")).toEqual([]);
    expect(diff(f("N", "Int"), "9007199254740993", "9007199254740992")).toEqual(["N"]);
    expect(diff(f("N", "Int"), "5", " 5 ")).toEqual([]);
    expect(diff(f("N", "Float"), "1.5", "1.50")).toEqual(["N"]);
    expect(diff(f("N", "Int"), "", undefined)).toEqual([]);
  });

  it("compares booleans and enums by value", () => {
    expect(diff(f("B", "Boolean"), true, true)).toEqual([]);
    expect(diff(f("B", "Boolean"), true, false)).toEqual(["B"]);
    expect(diff(f("B", "Boolean"), undefined, false)).toEqual(["B"]);
    expect(diff(f("E", "Enum"), "Open", "Open")).toEqual([]);
    expect(diff(f("E", "Enum"), "Open", "Closed")).toEqual(["E"]);
  });

  it("compares DateTime by instant, including a value without seconds", () => {
    const due = f("D", "DateTime");
    expect(diff(due, "2024-05-01T10:30:00", "2024-05-01T10:30")).toEqual([]);
    expect(diff(due, "2024-05-01T10:30:00", "2024-05-01T10:30:00.000")).toEqual([]);
    expect(diff(due, "2024-05-01T10:30:00", "2024-05-01T10:31")).toEqual(["D"]);
    expect(diff(due, "2024-05-01T10:30:00", "")).toEqual(["D"]);
    expect(diff(due, "", "")).toEqual([]);
    expect(diff(due, "", undefined)).toEqual([]);
    expect(diff(due, "", "2024-05-01T10:30")).toEqual(["D"]);
    expect(diff(due, "2024-05-01T10:30:00", "garbage")).toEqual(["D"]);
  });

  it("compares JSON structurally, ignoring key order and whitespace", () => {
    const json = f("J", "AddressInput");
    expect(
      diff(json, '{"a":1,"b":{"c":[1,2],"d":2}}', '{ "b": {"d":2, "c":[1,2]}, "a": 1 }'),
    ).toEqual([]);
    expect(diff(json, '{"a":1}', '{"a":2}')).toEqual(["J"]);
    expect(diff(json, "[1,2]", "[2,1]")).toEqual(["J"]);
    expect(diff(json, '{"n":9007199254740993}', '{"n":9007199254740992}')).toEqual(["J"]);
    expect(diff(json, '{"a":1}', "{")).toEqual(["J"]);
    expect(diff(json, '{"a":1}', "")).toEqual(["J"]);
    expect(diff(json, "", "  ")).toEqual([]);
    expect(diff(json, "", undefined)).toEqual([]);
    expect(diff(json, "", '{"a":1}')).toEqual(["J"]);
  });

  it("C10/H8: a PII field changes only when something was typed", () => {
    const pii = new Set(["S"]);
    expect(diff(f("S", "String"), "", "", pii)).toEqual([]);
    expect(diff(f("S", "String"), "", undefined, pii)).toEqual([]);
    expect(diff(f("S", "String"), "", "new", pii)).toEqual(["S"]);
  });

  it("lists changed fields in published order", () => {
    const editable = [f("A", "String"), f("B", "String"), f("C", "String")];
    expect(
      diffChangedFields(editable, { A: "1", B: "1", C: "1" }, { C: "2", A: "2", B: "1" }, NO_PII),
    ).toEqual(["A", "C"]);
  });
});

describe("buildPatchBody (H6, H13, H14, H16, H18)", () => {
  const editable = [
    f("Title", "String"),
    f("Count", "Int"),
    f("Price", "Float"),
    f("Active", "Boolean"),
    f("Due", "DateTime"),
    f("Status", "Enum", { enumValues: ["Open", "Closed"] }),
    ADDRESS,
    f("Flag", "Boolean"),
  ];

  it("H6/H18: contains only changed names that are editable, in published order", () => {
    const body = buildPatchBody(editable, ["Extra", "Count", "Title"], {
      Title: "New",
      Count: "4",
      Extra: "x",
    });
    expect(body).toBe('{"Title":"New","Count":4}');
  });

  it("H13: sends numbers and JSON verbatim, so large numbers are not rounded", () => {
    const address = '{"Street":"x","Geo":{"Lat":9007199254740993}}';
    const body = buildPatchBody(editable, ["Count", "Price", "Address"], {
      Count: " 9007199254740993 ",
      Price: "1.50",
      Address: address,
    });
    expect(body).toBe(`{"Count":9007199254740993,"Price":1.50,"Address":${address}}`);
    expect(body).toContain("9007199254740993");
  });

  it("H14: sends an empty string for a cleared String field", () => {
    expect(buildPatchBody(editable, ["Title"], { Title: "" })).toBe('{"Title":""}');
    expect(buildPatchBody(editable, ["Title"], {})).toBe('{"Title":""}');
  });

  it("escapes string values and keeps them exact", () => {
    expect(buildPatchBody(editable, ["Title"], { Title: ' a "quoted"\n ' })).toBe(
      '{"Title":" a \\"quoted\\"\\n "}',
    );
  });

  it("H16: sends DateTime as YYYY-MM-DDTHH:mm:ssZ", () => {
    expect(buildPatchBody(editable, ["Due"], { Due: "2024-05-01T10:30" })).toBe(
      '{"Due":"2024-05-01T10:30:00Z"}',
    );
    expect(buildPatchBody(editable, ["Due"], { Due: "2024-05-01T10:30:15" })).toBe(
      '{"Due":"2024-05-01T10:30:15Z"}',
    );
    expect(buildPatchBody(editable, ["Due"], { Due: " odd " })).toBe('{"Due":"odd"}');
  });

  it("H15: sends the enum member name and booleans as literals", () => {
    expect(
      buildPatchBody(editable, ["Active", "Status"], { Active: false, Status: "Closed" }),
    ).toBe('{"Active":false,"Status":"Closed"}');
  });

  it("H8: sends a boolean typed into a PII text input as its literal", () => {
    expect(buildPatchBody(editable, ["Flag"], { Flag: " true " })).toBe('{"Flag":true}');
  });

  it("C1: gives an empty object when nothing changed", () => {
    expect(buildPatchBody(editable, [], { Title: "x" })).toBe("{}");
  });
});

describe("checkJsonField (C11)", () => {
  it("C11: refuses invalid JSON and a duplicate key", () => {
    expect(checkJsonField("{", ADDRESS)).toEqual({ key: "RECORD_FIELD_INPUT.INVALID_JSON" });
    expect(checkJsonField('{"Street":"a","Street":"b"}', ADDRESS)).toEqual({
      key: "RECORD_FIELD_INPUT.INVALID_JSON",
    });
  });

  it("C11: refuses the null literal", () => {
    expect(checkJsonField("null", ADDRESS)).toEqual({ key: "RECORD_FIELD_INPUT.NULL_NOT_ALLOWED" });
  });

  it.each([
    ['{"Street":"x","Zip2":"1"}', "Zip2"],
    ['{"Geo":{"Lat":1,"Alt":2}}', "Geo.Alt"],
    ['{"Phones":[{"Number":"1"},{"Number":"2","Ext":"9"}]}', "Phones[1].Ext"],
  ])("C11: names the first unknown key of %s", (text, key) => {
    expect(checkJsonField(text, ADDRESS)).toEqual({
      key: "RECORD_FIELD_INPUT.UNKNOWN_KEY",
      params: { key },
    });
  });

  it("C11: checks each item of an array of DTOs", () => {
    expect(checkJsonField('[{"Qty":1},{"Qty":2,"X":1}]', LINES)).toEqual({
      key: "RECORD_FIELD_INPUT.UNKNOWN_KEY",
      params: { key: "[1].X" },
    });
    expect(checkJsonField('[{"Qty":1},{"Qty":2}]', LINES)).toBeNull();
  });

  it("accepts a value that fits the published shape", () => {
    expect(
      checkJsonField('{"Street":"x","Geo":{"Lat":1,"Lng":2},"Phones":[{"Number":"1"}]}', ADDRESS),
    ).toBeNull();
  });

  it("checks the container the published shape expects (rework R3), and no keys where it has no children", () => {
    expect(checkJsonField('{"type":"Point","coordinates":[1,2]}', f("Loc", "GeoJson"))).toBeNull();
    expect(checkJsonField('{"Qty":1,"X":2}', LINES)).toEqual({
      key: "RECORD_FIELD_INPUT.EXPECTED_ARRAY",
    });
    expect(checkJsonField("[1,2]", ADDRESS)).toEqual({ key: "RECORD_FIELD_INPUT.EXPECTED_OBJECT" });
    expect(checkJsonField('"text"', ADDRESS)).toEqual({
      key: "RECORD_FIELD_INPUT.EXPECTED_OBJECT",
    });
  });
});

describe("checkField (C11, C12)", () => {
  const int = f("N", "Int");
  const float = f("F", "Float");
  const due = f("D", "DateTime");

  it("C12: an emptied non-text input can't be cleared", () => {
    expect(checkField(int, "5", "", false)).toEqual({ key: "RECORD_FIELD_INPUT.CANT_BE_CLEARED" });
    expect(checkField(int, "5", "  ", false)).toEqual({
      key: "RECORD_FIELD_INPUT.CANT_BE_CLEARED",
    });
    expect(checkField(due, "2024-05-01T10:30:00", "", false)).toEqual({
      key: "RECORD_FIELD_INPUT.CANT_BE_CLEARED",
    });
    expect(checkField(ADDRESS, '{"Street":"x"}', "", false)).toEqual({
      key: "RECORD_FIELD_INPUT.CANT_BE_CLEARED",
    });
  });

  it("an empty field that started empty, a String and a PII field are fine", () => {
    expect(checkField(int, "", "", false)).toBeNull();
    expect(checkField(int, undefined, undefined, false)).toBeNull();
    expect(checkField(f("S", "String"), "a", "", false)).toBeNull();
    expect(checkField(int, "5", "", true)).toBeNull();
  });

  it.each([["1.5"], ["1e3"], ["abc"], ["+1"]])("C12: refuses %j as a whole number", (text) => {
    expect(checkField(int, "", text, false)).toEqual({
      key: "RECORD_FIELD_INPUT.INVALID_WHOLE_NUMBER",
    });
  });

  it.each([["-12"], ["9007199254740993"], [" 7 "]])("accepts %j as a whole number", (text) => {
    expect(checkField(int, "", text, false)).toBeNull();
  });

  it.each([["01"], ["1."], ["abc"], ["NaN"]])("C12: refuses %j as a number", (text) => {
    expect(checkField(float, "", text, false)).toEqual({
      key: "RECORD_FIELD_INPUT.INVALID_NUMBER",
    });
  });

  it.each([["0"], ["-1.25"], ["1e-7"], ["2.5E+10"]])("accepts %j as a number", (text) => {
    expect(checkField(float, "", text, false)).toBeNull();
  });

  it("checks DateTime text", () => {
    expect(checkField(due, "", "yesterday", false)).toEqual({
      key: "RECORD_FIELD_INPUT.INVALID_DATE_TIME",
    });
    expect(checkField(due, "", "2024-05-01T10:30", false)).toBeNull();
  });

  it("C11: checks JSON text against the published shape", () => {
    expect(checkField(ADDRESS, "", "null", false)).toEqual({
      key: "RECORD_FIELD_INPUT.NULL_NOT_ALLOWED",
    });
    expect(checkField(ADDRESS, "", '{"Nope":1}', false)).toEqual({
      key: "RECORD_FIELD_INPUT.UNKNOWN_KEY",
      params: { key: "Nope" },
    });
  });

  it("never blocks a switch or a select that is not PII", () => {
    expect(checkField(f("B", "Boolean"), true, undefined, false)).toBeNull();
    expect(checkField(f("E", "Enum", { enumValues: ["A"] }), "A", undefined, false)).toBeNull();
  });

  it("checks a PII boolean or enum typed as text", () => {
    const flag = f("B", "Boolean");
    const status = f("E", "Enum", { enumValues: ["Open"] });
    expect(checkField(flag, "", "", true)).toBeNull();
    expect(checkField(flag, "", "false", true)).toBeNull();
    expect(checkField(flag, "", "yes", true)).toEqual({ key: "RECORD_FIELD_INPUT.INVALID_VALUE" });
    expect(checkField(status, "", "Open", true)).toBeNull();
    expect(checkField(status, "", "Shut", true)).toEqual({
      key: "RECORD_FIELD_INPUT.INVALID_VALUE",
    });
    expect(checkField(f("E2", "Enum"), "", "Open", true)).toEqual({
      key: "RECORD_FIELD_INPUT.INVALID_VALUE",
    });
  });

  it("accepts any String text", () => {
    expect(checkField(f("S", "String"), "", "anything", false)).toBeNull();
  });
});

describe("mapProblemToFields (C2, C20)", () => {
  const names = ["Title", "Address", "Count"];

  it("C2: maps by the top segment and keeps the rest unmapped", () => {
    expect(
      mapProblemToFields(
        [
          { field: "Title", message: "must be unique" },
          { field: "Address.Street", message: "is required" },
          { field: "[0].x", message: "bad index" },
          { message: "no field" },
          { field: "Extra", message: "unknown field" },
          { field: "Lines[0].Qty", message: "not writable" },
        ],
        names,
      ),
    ).toEqual({
      byField: { Title: "must be unique", Address: "is required" },
      unmapped: ["bad index", "no field", "unknown field", "not writable"],
    });
  });

  it("C2: falls back to a case-insensitive match and joins messages of one field", () => {
    expect(
      mapProblemToFields(
        [
          { field: "title", message: "first" },
          { field: "Title", message: "second" },
          { field: "count[2]", message: "third" },
        ],
        names,
      ),
    ).toEqual({ byField: { Title: "first second", Count: "third" }, unmapped: [] });
  });

  it("prefers the exact name over a case-insensitive one", () => {
    expect(mapProblemToFields([{ field: "name", message: "m" }], ["Name", "name"]).byField).toEqual(
      { name: "m" },
    );
  });

  it("C20: with no form fields (delete dialog) every message is unmapped", () => {
    expect(mapProblemToFields([{ field: "Title", message: "m" }], [])).toEqual({
      byField: {},
      unmapped: ["m"],
    });
  });
});

describe("describeWriteFailure (spec §6.5)", () => {
  const problem = (extra: Partial<ProblemSummary> = {}): ProblemSummary => ({
    title: "Title",
    detail: "Detail",
    errors: [],
    ...extra,
  });
  const status = (code: number, p: ProblemSummary | null, traceId?: string): RecordFailure => ({
    ok: false,
    kind: "status",
    status: code,
    problem: p,
    ...(traceId && { traceId }),
  });
  const names = ["Title", "Count"];
  const NOTHING = { fieldErrors: {}, toast: [], close: false, refetch: false };

  it("aborted: nothing", () => {
    expect(describeWriteFailure({ ok: false, kind: "aborted" }, names, t)).toEqual(NOTHING);
  });

  it("C15 path-refused: the id toast, unchanged, no refetch", () => {
    expect(describeWriteFailure({ ok: false, kind: "path-refused" }, names, t)).toEqual({
      ...NOTHING,
      toast: ["RECORD_ACTIONS.ID_CANT_BE_USED"],
    });
  });

  it("C6 no-response: the didn't-complete toast, stays open, refetch once", () => {
    expect(describeWriteFailure({ ok: false, kind: "no-response" }, names, t)).toEqual({
      ...NOTHING,
      toast: ["RECORD_ACTIONS.REQUEST_DIDN_T_COMPLETE"],
      refetch: true,
    });
  });

  it("C3 404: toast with detail, closes, refetches", () => {
    expect(describeWriteFailure(status(404, problem()), names, t)).toEqual({
      ...NOTHING,
      toast: ["Detail"],
      close: true,
      refetch: true,
    });
  });

  it("C3 404 without a problem body: the generic toast, closes, refetches", () => {
    expect(describeWriteFailure(status(404, null), names, t)).toEqual({
      ...NOTHING,
      toast: ['RECORD_ACTIONS.GATEWAY_ANSWERED {"status":404}'],
      close: true,
      refetch: true,
    });
  });

  it.each([400, 409])(
    "C2 %s with errors: mapped under fields, the rest plus detail in one toast",
    (code) => {
      const failure = status(
        code,
        problem({
          detail: "Validation failed",
          errors: [
            { field: "Title", message: "must be unique" },
            { field: "Extra", message: "unknown field" },
          ],
        }),
      );
      expect(describeWriteFailure(failure, names, t)).toEqual({
        ...NOTHING,
        fieldErrors: { Title: "must be unique" },
        toast: ["unknown field", "Validation failed"],
      });
    },
  );

  it("C2 409 with errors and no detail: only the unmapped messages", () => {
    const failure = status(
      409,
      problem({ detail: undefined, errors: [{ field: "Title", message: "taken" }] }),
    );
    expect(describeWriteFailure(failure, names, t)).toEqual({
      ...NOTHING,
      fieldErrors: { Title: "taken" },
      toast: [],
    });
  });

  it.each([400, 401, 403, 413, 415])(
    "C4/C5 %s without errors: toast with detail, stays open",
    (code) => {
      expect(describeWriteFailure(status(code, problem()), names, t)).toEqual({
        ...NOTHING,
        toast: ["Detail"],
      });
    },
  );

  it("C5 500: toast with detail and traceId", () => {
    expect(describeWriteFailure(status(500, problem(), "00-abc-01"), names, t)).toEqual({
      ...NOTHING,
      toast: ["Detail", 'RECORD_ACTIONS.TRACE_ID {"traceId":"00-abc-01"}'],
    });
  });

  it("C5 500 without traceId: detail only", () => {
    expect(describeWriteFailure(status(500, problem()), names, t).toast).toEqual(["Detail"]);
  });

  it("uses the title when there is no detail, and the generic text when neither is set", () => {
    expect(
      describeWriteFailure(status(403, problem({ detail: undefined })), names, t).toast,
    ).toEqual(["Title"]);
    expect(
      describeWriteFailure(status(403, problem({ detail: "", title: "" })), names, t).toast,
    ).toEqual(['RECORD_ACTIONS.GATEWAY_ANSWERED {"status":403}']);
  });

  it.each([
    ["a 502 problem", 502, problem()],
    ["a 422 with errors", 422, problem({ errors: [{ field: "Title", message: "m" }] })],
    ["a 400 non-problem body", 400, null],
  ])("any other status or a non-problem body (%s): the generic toast", (_label, code, p) => {
    expect(describeWriteFailure(status(code, p), names, t)).toEqual({
      ...NOTHING,
      toast: [`RECORD_ACTIONS.GATEWAY_ANSWERED {"status":${code}}`],
    });
  });
});

describe("describeLoadFailure (spec §6.5)", () => {
  const status = (code: number, detail: string | null, traceId?: string): RecordFailure => ({
    ok: false,
    kind: "status",
    status: code,
    problem: detail === null ? null : { title: "T", detail, errors: [] },
    ...(traceId && { traceId }),
  });

  it("aborted: nothing", () => {
    expect(describeLoadFailure({ ok: false, kind: "aborted" }, t)).toEqual({ kind: "none" });
  });

  it("C15 path-refused: the id toast", () => {
    expect(describeLoadFailure({ ok: false, kind: "path-refused" }, t)).toEqual({
      kind: "refused",
      toast: ["RECORD_ACTIONS.ID_CANT_BE_USED"],
    });
  });

  it("C6 no-response: an inline error (with Retry)", () => {
    expect(describeLoadFailure({ ok: false, kind: "no-response" }, t)).toEqual({
      kind: "inline",
      message: "RECORD_EDIT_DRAWER.LOAD_DIDN_T_COMPLETE",
    });
  });

  it("C3 404: closes with a toast of the detail", () => {
    expect(describeLoadFailure(status(404, "No record"), t)).toEqual({
      kind: "gone",
      toast: ["No record"],
    });
  });

  it("500: inline detail and traceId", () => {
    expect(describeLoadFailure(status(500, "Boom", "tid"), t)).toEqual({
      kind: "inline",
      message: 'Boom RECORD_ACTIONS.TRACE_ID {"traceId":"tid"}',
    });
  });

  it.each([400, 401, 403])("%s: inline detail", (code) => {
    expect(describeLoadFailure(status(code, "Refused"), t)).toEqual({
      kind: "inline",
      message: "Refused",
    });
  });

  it("a 200 that is not a JSON object: the generic inline text", () => {
    expect(describeLoadFailure(status(200, null), t)).toEqual({
      kind: "inline",
      message: 'RECORD_ACTIONS.GATEWAY_ANSWERED {"status":200}',
    });
  });
});

describe("checkJsonField: published container shape (rework R3, #55 comment 7160177372)", () => {
  const id: ShapeField = { name: "Id", type: "String", isArray: true, isBase: false };
  const users: ShapeField = {
    name: "UserIds",
    type: "UsersInput",
    isArray: false,
    isBase: false,
    children: [id],
  };
  const lines: ShapeField = {
    name: "Lines",
    type: "LineInput",
    isArray: true,
    isBase: false,
    children: [id],
  };
  const geo: ShapeField = { name: "Where", type: "GeoJson", isArray: false, isBase: false };
  const tags: ShapeField = { name: "Tags", type: "String", isArray: true, isBase: false };
  const capped: ShapeField = { name: "Deep", type: "DeepInput", isArray: false, isBase: false };

  it.each([
    [users, '{"Id":["u1"]}', null],
    [users, "{}", null],
    [users, '{"Id":null}', null],
    [users, "[]", { key: "RECORD_FIELD_INPUT.EXPECTED_OBJECT" }],
    [users, '"x"', { key: "RECORD_FIELD_INPUT.EXPECTED_OBJECT" }],
    [
      users,
      '{"Id":"u1"}',
      { key: "RECORD_FIELD_INPUT.NESTED_EXPECTED_ARRAY", params: { path: "Id" } },
    ],
    [lines, "{}", { key: "RECORD_FIELD_INPUT.EXPECTED_ARRAY" }],
    [lines, '[{"Id":["a"]}, null]', null],
    [
      lines,
      '[{"Id":["a"]}, 3]',
      { key: "RECORD_FIELD_INPUT.NESTED_EXPECTED_OBJECT", params: { path: "[1]" } },
    ],
    [geo, "[0, 1]", { key: "RECORD_FIELD_INPUT.EXPECTED_OBJECT" }],
    [geo, '{"type":"Point","coordinates":[0,1]}', null],
    [tags, '["a"]', null],
    [tags, '"a"', { key: "RECORD_FIELD_INPUT.EXPECTED_ARRAY" }],
    // A DTO cut at the depth cap has no known children: it is left to the gateway.
    [capped, "[]", null],
  ])("%o with %s", (field, text, expected) => {
    expect(checkJsonField(text, field as ShapeField)).toEqual(expected);
  });

  it("gives an example of the published shape", () => {
    expect(jsonExample(users)).toBe('{"Id":["Sample text"]}');
    expect(jsonExample(lines)).toBe('[{"Id":["Sample text"]}]');
  });
});
