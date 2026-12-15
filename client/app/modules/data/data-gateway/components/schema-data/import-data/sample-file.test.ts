import { afterEach, describe, expect, it, vi } from "vitest";
import { buildSchema, introspectionFromSchema } from "graphql";
import type { ShapeField } from "@/modules/data/data-gateway/rest/entity-shape";
import {
  buildSampleFile,
  buildSampleRecords,
  downloadSampleFile,
} from "@/modules/data/data-gateway/components/schema-data/import-data/sample-file";

/** spec §7 example 1: `Product` with a reference field (`Category`) and a PII field (`Secret`). */
const PRODUCT_SDL = /* GraphQL */ `
  type Query {
    getProducts(input: String): ProductResult
  }
  type ProductResult {
    totalCount: Int
    items: [Product]
  }
  type Product {
    ItemId: String
    Name: String
    Price: Int
    Active: Boolean
    Category: String
    Secret: String
    Tags: [String]
  }
  input ProductInsertInput {
    ItemId: String
    Name: String!
    Price: Int
    Active: Boolean
    Category: String
    Secret: String
    Tags: [String]
    CreatedDate: String
  }
`;
const productIntrospection = () => ({ data: introspectionFromSchema(buildSchema(PRODUCT_SDL)) });

const field = (name: string, type: string, extra: Partial<ShapeField> = {}): ShapeField => ({
  name,
  type,
  isArray: false,
  isBase: false,
  ...extra,
});

describe("buildSampleFile", () => {
  it("builds spec example 1: two records, no ItemId, no reference or system fields, PII kept, Tags last (H4, H5)", () => {
    const sample = buildSampleFile(productIntrospection(), false, "Product", new Set(["Category"]));
    expect(sample).toEqual({
      fileName: "Product_sample.json",
      text: `${JSON.stringify(
        [
          { Name: "Sample text 1", Price: 1, Active: true, Secret: "Sample text 1", Tags: [] },
          { Name: "Sample text 2", Price: 2, Active: false, Secret: "Sample text 2", Tags: [] },
        ],
        null,
        2,
      )}\n`,
    });
    if (typeof sample !== "object") throw new Error("no sample");
    const records = JSON.parse(sample.text) as Record<string, unknown>[];
    expect(Object.keys(records[0])).toEqual(["Name", "Price", "Active", "Secret", "Tags"]);
  });

  it("samples an unknown scalar as a String", () => {
    const sdl = `
      scalar Decimal
      type Query { getPrices: PriceResult }
      type PriceResult { items: [Price] }
      type Price { Amount: Decimal }
      input PriceInsertInput { Amount: Decimal }
    `;
    const sample = buildSampleFile(
      { data: introspectionFromSchema(buildSchema(sdl)) },
      false,
      "Price",
      new Set(),
    );
    if (typeof sample !== "object") throw new Error("no sample");
    expect(JSON.parse(sample.text)).toEqual([
      { Amount: "Sample text 1", Tags: [] },
      { Amount: "Sample text 2", Tags: [] },
    ]);
  });

  it("is loading while the introspection loads and unavailable when it can't be read (C2)", () => {
    expect(buildSampleFile(undefined, true, "Product", new Set())).toBe("loading");
    expect(buildSampleFile(undefined, false, "Product", new Set())).toBe("unavailable");
    expect(buildSampleFile({ errors: [] }, false, "Product", new Set())).toBe("unavailable");
    expect(buildSampleFile(productIntrospection(), false, "Order", new Set())).toBe("unavailable");
  });
});

describe("buildSampleRecords", () => {
  it("gives the two records different values for every type and builds DTOs and lists the same way (H5)", () => {
    const fields = [
      field("S", "String"),
      field("I", "Int"),
      field("F", "Float"),
      field("B", "Boolean"),
      field("D", "DateTime"),
      field("E", "Enum", { enumValues: ["Low", "High"] }),
      field("G", "GeoJson"),
      field("L", "String", { isArray: true }),
      field("Address", "AddressInput", {
        children: [
          field("City", "String"),
          field("Lines", "LineInput", { isArray: true, children: [field("No", "Int")] }),
        ],
      }),
    ];
    const [first, second] = buildSampleRecords(fields, new Set());
    expect(first).toEqual({
      S: "Sample text 1",
      I: 1,
      F: 1.5,
      B: true,
      D: "2026-11-03T10:00:00Z",
      E: "Low",
      G: { type: "Point", coordinates: [8.5417, 47.3769] },
      L: ["Sample text 1"],
      Address: { City: "Sample text 1", Lines: [{ No: 1 }] },
      Tags: [],
    });
    expect(second).toMatchObject({
      S: "Sample text 2",
      I: 2,
      F: 2.5,
      B: false,
      D: "2026-11-04T10:00:00Z",
      E: "High",
      G: { type: "Point", coordinates: [8.5427, 47.3769] },
      Address: { City: "Sample text 2", Lines: [{ No: 2 }] },
    });
  });

  it("leaves out reference fields at their path, top-level or inside a DTO", () => {
    const fields = [
      field("Owner", "String"),
      field("Address", "AddressInput", {
        children: [field("Owner", "String"), field("City", "String")],
      }),
    ];
    const [record] = buildSampleRecords(fields, new Set(["Address.Owner"]));
    expect(record).toEqual({
      Owner: "Sample text 1",
      Address: { City: "Sample text 1" },
      Tags: [],
    });
    const [topOnly] = buildSampleRecords(fields, new Set(["Owner"]));
    expect(topOnly).toEqual({
      Address: { Owner: "Sample text 1", City: "Sample text 1" },
      Tags: [],
    });
  });

  it("builds a 200-field sample in at most 100 ms (median of 5 after a warm-up, P-a, D24)", () => {
    const dto = field("Dto", "DtoInput", {
      children: Array.from({ length: 10 }, (_, i) => field(`Child${i}`, i % 2 ? "Int" : "String")),
    });
    const fields = [
      ...Array.from({ length: 190 }, (_, i) =>
        field(`Field${i}`, ["String", "Int", "Float", "Boolean", "DateTime"][i % 5]),
      ),
      ...Array.from({ length: 10 }, (_, i) => ({ ...dto, name: `Dto${i}` })),
    ];
    const references = new Set(["Field3", "Dto1.Child2"]);
    buildSampleRecords(fields, references);
    const times = Array.from({ length: 5 }, () => {
      const started = performance.now();
      JSON.stringify(buildSampleRecords(fields, references), null, 2);
      return performance.now() - started;
    }).sort((a, b) => a - b);
    expect(times[2]).toBeLessThanOrEqual(100);
  });
});

describe("downloadSampleFile", () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it("saves the text through a temporary object URL and revokes it, without a request (H4)", () => {
    const createObjectURL = vi.fn(() => "blob:sample");
    const revokeObjectURL = vi.fn();
    vi.stubGlobal("URL", Object.assign(URL, { createObjectURL, revokeObjectURL }));
    const fetchSpy = vi.spyOn(globalThis, "fetch");
    const click = vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(() => {});

    vi.useFakeTimers();
    downloadSampleFile({ fileName: "Product_sample.json", text: "[]\n" });

    expect(createObjectURL).toHaveBeenCalledWith(expect.any(Blob));
    expect(click).toHaveBeenCalledTimes(1);
    const link = click.mock.contexts[0] as HTMLAnchorElement;
    expect(link.download).toBe("Product_sample.json");
    expect(link.isConnected).toBe(false);
    expect(revokeObjectURL).not.toHaveBeenCalled();
    vi.runAllTimers();
    expect(revokeObjectURL).toHaveBeenCalledWith("blob:sample");
    expect(fetchSpy).not.toHaveBeenCalled();
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });
});
