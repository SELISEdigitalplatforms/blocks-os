import { describe, expect, it } from "vitest";
import type { IApiVerificationItem } from "../models/api-verification.model";
import {
  filterApis,
  isCheckLeftOver,
  nextChoice,
  serviceLabel,
  servicesOf,
  showsCheck,
  showsOptions,
  sortApis,
  switchBlock,
} from "./api-verification-rows";

const api = (over: Partial<IApiVerificationItem> = {}): IApiVerificationItem => ({
  apiName: "os.secret.set",
  service: "blocks-os-net-react",
  supportsCaptcha: true,
  supportsMfa: true,
  isPublic: false,
  inCatalog: true,
  requireCaptcha: false,
  requireMfa: false,
  allowUserless: false,
  allowBackground: false,
  ...over,
});

const ALL = { canSave: true, canDelete: true };
const AVAILABLE = { captchaAvailable: true, mfaAvailable: true };

describe("api verification rows", () => {
  it("shows blocks-os for its service name and other services as stored", () => {
    expect(serviceLabel("blocks-os-net-react")).toBe("blocks-os");
    expect(serviceLabel("blocks-iam")).toBe("blocks-iam");
  });

  it("sorts by service, then API name, and lists each service once", () => {
    const apis = [
      api({ apiName: "os.secret.set" }),
      api({ apiName: "iam.user.update", service: "blocks-iam" }),
      api({ apiName: "os.mail.send" }),
      api({ apiName: "iam.role.update", service: "blocks-iam" }),
    ];
    expect(sortApis(apis).map((a) => a.apiName)).toEqual([
      "iam.role.update",
      "iam.user.update",
      "os.mail.send",
      "os.secret.set",
    ]);
    expect(servicesOf(apis)).toEqual(["blocks-iam", "blocks-os-net-react"]);
  });

  it("filters by API name or service, together with the service filter (H16)", () => {
    const apis = [
      api({ apiName: "os.secret.set" }),
      api({ apiName: "iam.user.update", service: "blocks-iam" }),
    ];
    expect(filterApis(apis, " SECRET ", "").map((a) => a.apiName)).toEqual(["os.secret.set"]);
    expect(filterApis(apis, "blocks-os", "").map((a) => a.apiName)).toEqual(["os.secret.set"]);
    expect(filterApis(apis, "", "blocks-iam").map((a) => a.apiName)).toEqual(["iam.user.update"]);
    expect(filterApis(apis, "secret", "blocks-iam")).toEqual([]);
    expect(filterApis(apis, "", "")).toHaveLength(2);
  });

  it("resets both options when the last check goes off", () => {
    const on = api({ requireCaptcha: true, allowUserless: true, allowBackground: true });
    expect(nextChoice(on, "requireCaptcha", false)).toEqual({
      requireCaptcha: false,
      requireMfa: false,
      allowUserless: false,
      allowBackground: false,
    });
    expect(nextChoice(on, "requireMfa", true)).toEqual({
      requireCaptcha: true,
      requireMfa: true,
      allowUserless: true,
      allowBackground: true,
    });
  });

  it("shows a check only when supported or still on, and options only while a check is on and never for a public API (H17)", () => {
    expect(showsCheck(api({ supportsMfa: false }), "requireMfa")).toBe(false);
    expect(showsCheck(api({ supportsMfa: false, requireMfa: true }), "requireMfa")).toBe(true);
    expect(showsCheck(api({ inCatalog: false, requireCaptcha: true }), "requireCaptcha")).toBe(
      true,
    );
    expect(showsCheck(api({ inCatalog: false }), "requireCaptcha")).toBe(false);
    expect(showsOptions(api())).toBe(false);
    expect(showsOptions(api({ requireMfa: true }))).toBe(true);
    expect(showsOptions(api({ requireCaptcha: true, isPublic: true }))).toBe(false);
    expect(
      isCheckLeftOver(api({ supportsCaptcha: false, requireCaptcha: true }), "requireCaptcha"),
    ).toBe(true);
    expect(isCheckLeftOver(api({ requireCaptcha: true }), "requireCaptcha")).toBe(false);
  });

  it("allows every switch with save and delete when configured", () => {
    expect(switchBlock(api(), "requireCaptcha", ALL, AVAILABLE)).toBeNull();
    expect(switchBlock(api({ requireCaptcha: true }), "requireCaptcha", ALL, AVAILABLE)).toBeNull();
    expect(switchBlock(api({ requireCaptcha: true }), "allowUserless", ALL, AVAILABLE)).toBeNull();
  });

  it("blocks everything for a viewer (H8)", () => {
    const none = { canSave: false, canDelete: false };
    expect(switchBlock(api(), "requireCaptcha", none, AVAILABLE)).toBe("view-only");
    expect(switchBlock(api({ requireMfa: true }), "requireMfa", none, AVAILABLE)).toBe("view-only");
  });

  it("with save only blocks just the last check going off (H8)", () => {
    const saveOnly = { canSave: true, canDelete: false };
    expect(switchBlock(api({ requireMfa: true }), "requireMfa", saveOnly, AVAILABLE)).toBe(
      "needs-delete",
    );
    expect(
      switchBlock(
        api({ requireMfa: true, requireCaptcha: true }),
        "requireMfa",
        saveOnly,
        AVAILABLE,
      ),
    ).toBeNull();
    expect(
      switchBlock(api({ requireMfa: true }), "allowBackground", saveOnly, AVAILABLE),
    ).toBeNull();
    expect(switchBlock(api(), "requireCaptcha", saveOnly, AVAILABLE)).toBeNull();
  });

  it("with delete only allows just the last check going off (H8)", () => {
    const deleteOnly = { canSave: false, canDelete: true };
    expect(switchBlock(api({ requireMfa: true }), "requireMfa", deleteOnly, AVAILABLE)).toBeNull();
    expect(
      switchBlock(
        api({ requireMfa: true, requireCaptcha: true }),
        "requireMfa",
        deleteOnly,
        AVAILABLE,
      ),
    ).toBe("delete-only");
    expect(switchBlock(api(), "requireCaptcha", deleteOnly, AVAILABLE)).toBe("delete-only");
    expect(switchBlock(api({ requireMfa: true }), "allowUserless", deleteOnly, AVAILABLE)).toBe(
      "delete-only",
    );
  });

  it("blocks switching a check on while it is not configured, but never switching it off (H6)", () => {
    const none = { captchaAvailable: false, mfaAvailable: false };
    expect(switchBlock(api(), "requireCaptcha", ALL, none)).toBe("not-configured");
    expect(switchBlock(api(), "requireMfa", ALL, none)).toBe("not-configured");
    expect(switchBlock(api({ requireCaptcha: true }), "requireCaptcha", ALL, none)).toBeNull();
  });

  it("lets an API that left the list, or a check no longer offered, only go off (H13)", () => {
    const gone = api({
      inCatalog: false,
      supportsCaptcha: false,
      supportsMfa: false,
      requireCaptcha: true,
    });
    expect(switchBlock(gone, "requireCaptcha", ALL, AVAILABLE)).toBeNull();
    expect(switchBlock(gone, "requireMfa", ALL, AVAILABLE)).toBe("only-off");
    expect(switchBlock(gone, "allowUserless", ALL, AVAILABLE)).toBe("only-off");
    expect(
      switchBlock({ ...gone, allowUserless: true }, "allowUserless", ALL, AVAILABLE),
    ).toBeNull();
  });
});
