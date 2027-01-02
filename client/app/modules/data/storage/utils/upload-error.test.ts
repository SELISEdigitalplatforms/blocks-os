import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { HttpClient } from "@seliseblocks/genesis-os/lib";
import {
  StorageTransferError,
  UploadReasonError,
  readUploadError,
} from "@/modules/data/storage/utils/upload-error";

/**
 * The reader of os#660 §6.1 against the real HTTP client: each answer of §6.1.1 goes through
 * `HttpClient` with a stubbed `fetch`, so the errors are exactly what the upload window catches.
 */

const client = new HttpClient({ baseURL: "https://api.example.test" });
const fetchMock = vi.fn();

type Body = { text: string; type: string } | undefined;

const json = (value: unknown): Body => ({ text: JSON.stringify(value), type: "application/json" });

/** The error the client throws for one answer. A 401 is not renewed, so its body is read. */
const failureFor = async (status: number, body?: Body): Promise<unknown> => {
  fetchMock.mockResolvedValueOnce(
    new Response(body?.text ?? null, {
      status,
      headers: body ? { "content-type": body.type } : {},
    }),
  );
  try {
    await client.post("/upload", {}, undefined, {
      skipTokenRotation: true,
      skipSessionCheck: true,
    });
  } catch (error) {
    return error;
  }
  throw new Error(`the answer ${status} did not fail`);
};

const lostConnection = async (): Promise<unknown> => {
  fetchMock.mockRejectedValueOnce(new TypeError("Failed to fetch"));
  try {
    await client.post("/upload", {}, undefined, {
      skipTokenRotation: true,
      skipSessionCheck: true,
    });
  } catch (error) {
    return error;
  }
  throw new Error("a lost connection did not fail");
};

const REASON = { kind: "reason", text: "Forbidden: Example_Reason" };

beforeEach(() => {
  fetchMock.mockReset();
  vi.stubGlobal("fetch", fetchMock);
});

afterEach(() => {
  vi.unstubAllGlobals();
});

describe("readUploadError (os#660 §6.1)", () => {
  it.each([401, 403, 503])(
    "401 and 403 with a reason: a platform refusal %i gives its reason (H1)",
    async (status) => {
      const error = await failureFor(
        status,
        json({ IsSuccess: false, Errors: { Message: "Forbidden: Example_Reason" } }),
      );
      expect(readUploadError(error)).toEqual(REASON);
    },
  );

  it("an access refusal with RequiredAccess gives the access text", async () => {
    const error = await failureFor(
      403,
      json({
        IsSuccess: false,
        Errors: { Message: "Forbidden: Feature_Access_Denied", RequiredAccess: "storage::edit" },
      }),
    );
    expect(readUploadError(error)).toEqual({ kind: "access" });
  });

  it("403 without a body gives the access text (C1)", async () => {
    expect(readUploadError(await failureFor(403))).toEqual({ kind: "access" });
  });

  it("400 with a list: the first text of the field (H2)", async () => {
    const error = await failureFor(
      400,
      json({
        type: "https://tools.ietf.org/html/rfc9110#section-15.5.1",
        title: "One or more validation errors occurred.",
        status: 400,
        errors: { Name: ["Name is required.", "Name is too short."] },
      }),
    );
    expect(readUploadError(error)).toEqual({ kind: "reason", text: "Name is required." });
  });

  it("a list with a blank first text gives the next text", async () => {
    const error = await failureFor(400, json({ errors: { Name: ["  ", "Name is too short."] } }));
    expect(readUploadError(error)).toEqual({ kind: "reason", text: "Name is too short." });
  });

  it("the API's usual refusal gives its text", async () => {
    const error = await failureFor(409, json({ isSuccess: false, errors: { Name: "bad name" } }));
    expect(readUploadError(error)).toEqual({ kind: "reason", text: "bad name" });
  });

  it("a file over the request limit gives its code, for the window's size text", async () => {
    const error = await failureFor(413, json({ File: "request_body_exceeds_maximum_allowed" }));
    expect(readUploadError(error)).toEqual({
      kind: "reason",
      text: "request_body_exceeds_maximum_allowed",
    });
  });

  it("a 4xx problem answer gives its detail, never its type, title or instance", async () => {
    const error = await failureFor(
      409,
      json({
        type: "https://tools.ietf.org/html/rfc9110#section-15.5.10",
        title: "Conflict",
        status: 409,
        detail: "A file with this name already exists.",
        instance: "/api/data/upload",
      }),
    );
    expect(readUploadError(error)).toEqual({
      kind: "reason",
      text: "A file with this name already exists.",
    });
  });

  it("500 problem answer: the general sentence, not its filler (C2)", async () => {
    const error = await failureFor(
      500,
      json({
        type: "https://tools.ietf.org/html/rfc9110#section-15.6.1",
        title: "An error occurred while processing your request.",
        status: 500,
        detail: "An unexpected error occurred.",
        instance: "/api/data/upload",
      }),
    );
    expect(readUploadError(error)).toEqual({ kind: "unknown" });
  });

  it.each([
    [502, "<html><body>Bad gateway</body></html>", "text/html"],
    [500, "<Error><Code>InternalError</Code></Error>", "application/xml"],
  ])("an HTML or XML body with %i gives the general sentence", async (status, text, type) => {
    expect(readUploadError(await failureFor(status, { text, type }))).toEqual({ kind: "unknown" });
  });

  it("an XML 403 of the console's server has no usable text: the access text", async () => {
    const error = await failureFor(403, {
      text: "<Error>AccessDenied</Error>",
      type: "application/xml",
    });
    expect(readUploadError(error)).toEqual({ kind: "access" });
  });

  it("lost connection gives the connection sentence, never the browser's text (C3)", async () => {
    expect(readUploadError(await lostConnection())).toEqual({ kind: "connection" });
  });

  it("an answer that cannot be parsed gives the connection sentence (C3)", async () => {
    const error = await failureFor(200, { text: "{not json", type: "application/json" });
    expect(readUploadError(error)).toEqual({ kind: "connection" });
  });

  it("an HTML page instead of an answer (200) gives the connection sentence", async () => {
    const error = await failureFor(200, { text: "<html></html>", type: "text/html" });
    expect(readUploadError(error)).toEqual({ kind: "connection" });
  });

  it("a text as body gives the text", async () => {
    const error = await failureFor(400, json({ errors: "The folder was deleted." }));
    expect(readUploadError(error)).toEqual({ kind: "reason", text: "The folder was deleted." });
  });

  it("an answer without errors gives its message", async () => {
    const error = await failureFor(400, json({ isSuccess: false, message: "Storage is full." }));
    expect(readUploadError(error)).toEqual({ kind: "reason", text: "Storage is full." });
  });

  it.each([
    ["a web address", "See https://example.test/help"],
    ["JSON", '{"code":1}'],
    ["a list", "[1,2]"],
    ["only digits", "403"],
    ["the client's filler", "Request failed"],
    ["the other filler", "Something went wrong"],
    ["a blank text", "   "],
  ])("%s is no reason", async (_label, text) => {
    const error = await failureFor(400, json({ errors: { Name: text } }));
    expect(readUploadError(error)).toEqual({ kind: "unknown" });
  });

  it("a 403 whose only text is not usable gives the access text", async () => {
    const error = await failureFor(403, json({ errors: { general: "Request failed" } }));
    expect(readUploadError(error)).toEqual({ kind: "access" });
  });

  it("the provider's 403 gives the general sentence, not the access text or its reason (C4)", async () => {
    const error = await failureFor(403, json({ errors: { Message: "Forbidden: Example_Reason" } }));
    expect(readUploadError(new StorageTransferError(error))).toEqual({ kind: "unknown" });
    expect(readUploadError(new StorageTransferError(await failureFor(403)))).toEqual({
      kind: "unknown",
    });
  });

  it("a lost connection during the transfer gives the connection sentence (C3)", async () => {
    expect(readUploadError(new StorageTransferError(await lostConnection()))).toEqual({
      kind: "connection",
    });
  });

  it("the window's own error gives its text", () => {
    expect(
      readUploadError(new UploadReasonError("File is larger than the 5 MB upload limit")),
    ).toEqual({
      kind: "reason",
      text: "File is larger than the 5 MB upload limit",
    });
  });

  it("an unexpected program error gives the general sentence", () => {
    expect(readUploadError(new TypeError("x is undefined"))).toEqual({ kind: "unknown" });
    expect(readUploadError("oops")).toEqual({ kind: "unknown" });
    expect(readUploadError(undefined)).toEqual({ kind: "unknown" });
  });
});
