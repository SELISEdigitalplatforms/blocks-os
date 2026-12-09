import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { IDomain, IEnvRepository } from "@/models/project.model";

const h = vi.hoisted(() => ({
  mutateAsync: vi.fn(),
  isPending: false,
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
}));

vi.mock("@/hooks/use-project", () => ({
  useUpdateRepositories: () => ({ mutateAsync: h.mutateAsync, isPending: h.isPending }),
}));
vi.mock("@seliseblocks/genesis-os/utils", () => ({
  showErrorToast: (...a: unknown[]) => h.showErrorToast(...a),
  showSuccessToast: (...a: unknown[]) => h.showSuccessToast(...a),
}));

import { SetCustomDomainDialog } from "./dialog";

const ASIF = "https://asif.example.online";
const TEST = "https://test.example.online";

const app = (domain: string, over: Partial<IDomain> = {}): IDomain => ({
  domain,
  cookieDomain: "example.online",
  isDomainVerified: true,
  domainType: "Custom",
  ...over,
});

// Example project P (spec §7): two verified custom domains, one platform subdomain.
const applications: IDomain[] = [
  app(ASIF),
  app(TEST),
  app("https://p.dev.slsblx.com", { domainType: "PlatformSubdomain" }),
  app("https://pending.example.online", { isDomainVerified: false }),
  app(ASIF), // a duplicate entry lists once
];

const repo = (over: Partial<IEnvRepository> = {}): IEnvRepository => ({
  itemId: "repo-1",
  repoName: "org/app",
  repoUrl: "https://github.com/org/app",
  defaultDeploymentUrl: "https://app.dev.slsblx.com",
  customDeploymentUrl: null,
  customDeploymentUrls: [],
  lastDeploymentDate: "2026-12-09T00:00:00",
  ...over,
});

/** The parent owns `open`, as repo-table does, so closing really unmounts the dialog. */
const Harness = ({
  target,
  domains,
  onOpenChange,
}: {
  target: IEnvRepository;
  domains: IDomain[];
  onOpenChange: (open: boolean) => void;
}) => {
  const [open, setOpen] = useState(true);
  return (
    <SetCustomDomainDialog
      open={open}
      onOpenChange={(next) => {
        onOpenChange(next);
        setOpen(next);
      }}
      repo={open ? target : null}
      domains={domains}
      projectKey="tenant-1"
      projectEnv="dev"
    />
  );
};

const renderDialog = (target: IEnvRepository = repo(), domains: IDomain[] = applications) => {
  const onOpenChange = vi.fn();
  const user = userEvent.setup();
  render(<Harness target={target} domains={domains} onOpenChange={onOpenChange} />);
  return { onOpenChange, user };
};

/** The checklist: a fieldset whose legend is "Verified domains". */
const checklist = () => {
  const legend = screen.getByText("Verified domains");
  expect(legend.tagName).toBe("LEGEND");
  return legend.closest("fieldset") as HTMLElement;
};

const rowLabels = () =>
  within(checklist())
    .getAllByRole("checkbox")
    .map((box) => box.closest("label")?.textContent ?? "");

const checkbox = (value: string) =>
  within(screen.getByText(value).closest("label") as HTMLElement).getByRole("checkbox");

const isTicked = (value: string) => checkbox(value).getAttribute("aria-checked") === "true";

const primaryRow = () => screen.getByText("Primary").closest("label")?.textContent ?? "";

const saveButton = () => screen.getByRole("button", { name: "Save" }) as HTMLButtonElement;

const sentDomains = () =>
  (h.mutateAsync.mock.calls[0][0] as { repoWithDomains: Record<string, unknown>[] })
    .repoWithDomains;

describe("SetCustomDomainDialog", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.isPending = false;
    h.mutateAsync.mockResolvedValue({ isSuccess: true });
  });

  describe("D1 open", () => {
    it("H4/C1: lists the verified custom domains, unticked, without platform subdomains, unverified domains or duplicates", () => {
      renderDialog();

      expect(screen.getByRole("dialog", { name: "Custom domains" })).toBeTruthy();
      expect(screen.getByText("Choose the verified domains org/app serves.")).toBeTruthy();
      expect(rowLabels()).toEqual([ASIF, TEST]);
      expect(isTicked(ASIF)).toBe(false);
      expect(isTicked(TEST)).toBe(false);
      expect(screen.queryByText("Primary")).toBeNull();
      expect(
        screen.getByText(/^0 selected\. Unverified domains aren't listed: verify them in/),
      ).toBeTruthy();
      expect(screen.getByText("Changes apply on the next deployment.")).toBeTruthy();
      // C3: nothing changed yet.
      expect(saveButton().disabled).toBe(true);
    });

    it("H4: lists the current domains first, ticked and in stored order, the first one Primary", () => {
      renderDialog(repo({ customDeploymentUrls: [TEST, ASIF] }));

      expect(rowLabels()).toEqual([`${TEST}Primary`, ASIF]);
      expect(isTicked(TEST)).toBe(true);
      expect(isTicked(ASIF)).toBe(true);
      expect(screen.getByText(/^2 selected\./)).toBeTruthy();
      expect(saveButton().disabled).toBe(true);
    });

    it("C2: keeps a current domain that is no longer verified, ticked, so it can be removed", () => {
      renderDialog(repo({ customDeploymentUrls: ["https://legacy.example.org"] }));

      expect(rowLabels()).toEqual(["https://legacy.example.orgPrimary", ASIF, TEST]);
      expect(isTicked("https://legacy.example.org")).toBe(true);
    });

    it("C1: a platform subdomain that is already a current domain is still listed", () => {
      renderDialog(repo({ customDeploymentUrls: ["https://p.dev.slsblx.com"] }));

      expect(rowLabels()[0]).toBe("https://p.dev.slsblx.comPrimary");
    });

    it("C16: treats the old single value as a one-entry list, matching its host to the same row", () => {
      renderDialog(
        repo({ customDeploymentUrl: "https://Asif.Example.online/", customDeploymentUrls: null }),
      );

      expect(rowLabels()).toEqual(["https://Asif.Example.online/Primary", TEST]);
    });

    it("C15/P1: opening makes no request", () => {
      const fetchSpy = vi.spyOn(globalThis, "fetch");
      renderDialog(repo({ customDeploymentUrls: [ASIF] }));

      expect(h.mutateAsync).not.toHaveBeenCalled();
      expect(fetchSpy).not.toHaveBeenCalled();
      fetchSpy.mockRestore();
    });
  });

  it("D2/H5: ticking appends, so Primary stays on the first ticked domain", async () => {
    const { user } = renderDialog();

    await user.click(checkbox(TEST));
    await user.click(checkbox(ASIF));

    expect(primaryRow()).toContain(TEST);
    expect(screen.getByText(/^2 selected\./)).toBeTruthy();
    expect(saveButton().disabled).toBe(false);
  });

  it("C3: Save stays disabled once the ticks are back to the current list", async () => {
    const { user } = renderDialog(repo({ customDeploymentUrls: [ASIF] }));

    await user.click(checkbox(ASIF));
    expect(saveButton().disabled).toBe(false);
    await user.click(checkbox(ASIF));

    expect(saveButton().disabled).toBe(true);
  });

  it("C3: reordering counts as a change", async () => {
    const { user } = renderDialog(repo({ customDeploymentUrls: [ASIF, TEST] }));

    await user.click(checkbox(ASIF));
    await user.click(checkbox(ASIF));

    expect(primaryRow()).toContain(TEST);
    expect(saveButton().disabled).toBe(false);
  });

  it("H6/H7: Save sends the ticked list in order in one request, then confirms and closes", async () => {
    const { user, onOpenChange } = renderDialog();
    await user.click(checkbox(TEST));
    await user.click(checkbox(ASIF));

    await user.click(saveButton());

    await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
    expect(h.mutateAsync).toHaveBeenCalledWith({
      projectKey: "tenant-1",
      projectEnv: "dev",
      repoWithDomains: [
        {
          repoId: "repo-1",
          repoUrl: "https://github.com/org/app",
          customDeploymentDomains: [TEST, ASIF],
        },
      ],
    });
    expect(sentDomains()[0]).not.toHaveProperty("customDeploymentDomain");
    expect(h.showSuccessToast).toHaveBeenCalledWith({ description: "Custom domains saved" });
    expect(onOpenChange).toHaveBeenCalledWith(false);
  });

  it("D3/H8: unticking a current domain warns that it stays live and moves Primary", async () => {
    const { user } = renderDialog(repo({ customDeploymentUrls: [TEST, ASIF] }));

    await user.click(checkbox(TEST));

    expect(primaryRow()).toContain(ASIF);
    expect(
      screen.getByText(
        `${TEST} stays live until this repository's next deployment. To move it to another repository, redeploy this one first.`,
      ),
    ).toBeTruthy();
    await user.click(saveButton());
    await waitFor(() => expect(sentDomains()[0].customDeploymentDomains).toEqual([ASIF]));
  });

  it("D3: names every unticked domain when several stay live", async () => {
    const third = "https://third.example.online";
    const { user } = renderDialog(repo({ customDeploymentUrls: [TEST, ASIF, third] }));

    await user.click(checkbox(TEST));
    await user.click(checkbox(ASIF));

    expect(
      screen.getByText(
        new RegExp(`^${TEST}, ${ASIF} stay live until this repository's next deployment\\.`),
      ),
    ).toBeTruthy();
  });

  it("D4/H9: unticking everything warns about no custom domain and saves an empty list", async () => {
    const { user } = renderDialog(repo({ customDeploymentUrls: [TEST, ASIF] }));

    await user.click(checkbox(TEST));
    await user.click(checkbox(ASIF));

    expect(
      screen.getByText(/^This repository will have no custom domain after its next deployment\./),
    ).toBeTruthy();
    expect(screen.queryByText(/stays? live until/)).toBeNull();
    expect(saveButton().disabled).toBe(false);
    await user.click(saveButton());
    await waitFor(() => expect(sentDomains()[0].customDeploymentDomains).toEqual([]));
  });

  it("D5: Save is disabled while the request runs; Cancel stays enabled", async () => {
    h.isPending = true;
    const { user } = renderDialog();
    await user.click(checkbox(TEST));

    expect(saveButton().disabled).toBe(true);
    expect((screen.getByRole("button", { name: "Cancel" }) as HTMLButtonElement).disabled).toBe(
      false,
    );
  });

  describe("D6 refused by the server", () => {
    const refusal =
      "test.example.online is already used by another repository. Remove it there first.";

    it("C4: shows the message under the refused row and keeps the dialog open with its ticks", async () => {
      h.mutateAsync.mockResolvedValueOnce({
        isSuccess: false,
        statusCode: 400,
        message: "Custom domains not saved.",
        errors: { "test.example.online": refusal },
      });
      const { user, onOpenChange } = renderDialog();
      await user.click(checkbox(TEST));
      await user.click(checkbox(ASIF));

      await user.click(saveButton());

      const message = await screen.findByText(refusal);
      const box = checkbox(TEST);
      expect(box.getAttribute("aria-invalid")).toBe("true");
      expect(box.getAttribute("aria-describedby")).toBe(message.id);
      expect(checkbox(ASIF).getAttribute("aria-invalid")).toBeNull();
      expect(screen.getByText("Nothing was saved.")).toBeTruthy();
      expect(h.showErrorToast).not.toHaveBeenCalled();
      expect(onOpenChange).not.toHaveBeenCalled();
      expect(isTicked(TEST) && isTicked(ASIF)).toBe(true);
    });

    it("D6: changing a tick clears the row errors", async () => {
      h.mutateAsync.mockResolvedValueOnce({
        isSuccess: false,
        errors: { "test.example.online": refusal },
      });
      const { user } = renderDialog();
      await user.click(checkbox(TEST));
      await user.click(saveButton());
      await screen.findByText(refusal);

      await user.click(checkbox(ASIF));

      expect(screen.queryByText(refusal)).toBeNull();
      expect(screen.queryByText("Nothing was saved.")).toBeNull();
      expect(checkbox(TEST).getAttribute("aria-invalid")).toBeNull();
    });

    it("C5: errors under repoWithDomains, or for no row, go to the error toast", async () => {
      h.mutateAsync.mockResolvedValueOnce({
        isSuccess: false,
        errors: {
          repoWithDomains: "Couldn't check this project's domains. Try again.",
          "elsewhere.example.org":
            "elsewhere.example.org is not a verified domain of this project.",
          "test.example.online": refusal,
        },
      });
      const { user } = renderDialog();
      await user.click(checkbox(TEST));

      await user.click(saveButton());

      await waitFor(() =>
        expect(h.showErrorToast).toHaveBeenCalledWith({
          errors: {
            repoWithDomains: "Couldn't check this project's domains. Try again.",
            "elsewhere.example.org":
              "elsewhere.example.org is not a verified domain of this project.",
          },
        }),
      );
      expect(screen.getByText(refusal)).toBeTruthy();
    });

    it("§6.4: a refusal without errors shows its message in the error toast", async () => {
      h.mutateAsync.mockResolvedValueOnce({ isSuccess: false, message: "Something went wrong." });
      const { user, onOpenChange } = renderDialog();
      await user.click(checkbox(TEST));

      await user.click(saveButton());

      await waitFor(() =>
        expect(h.showErrorToast).toHaveBeenCalledWith({ errors: "Something went wrong." }),
      );
      expect(screen.queryByText("Nothing was saved.")).toBeNull();
      expect(onOpenChange).not.toHaveBeenCalled();
    });
  });

  it("D9/C6: a request that throws shows the error toast and keeps the dialog open", async () => {
    h.mutateAsync.mockRejectedValueOnce({ errors: { network: "offline" } });
    const { user, onOpenChange } = renderDialog();
    await user.click(checkbox(TEST));

    await user.click(saveButton());

    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({ errors: { network: "offline" } }),
    );
    expect(onOpenChange).not.toHaveBeenCalled();
    expect(screen.getByRole("dialog")).toBeTruthy();
  });

  it("D7/C7: with no current and no verified custom domain, shows the empty state with Save disabled", () => {
    renderDialog(repo(), [app("https://p.dev.slsblx.com", { domainType: "PlatformSubdomain" })]);

    expect(screen.getByText("No verified custom domains yet")).toBeTruthy();
    expect(
      screen.getByText(
        "Add a domain and verify it in Domains. Platform domains (*.slsblx.com) can't be used as custom domains.",
      ),
    ).toBeTruthy();
    expect(screen.queryByRole("checkbox")).toBeNull();
    expect(saveButton().disabled).toBe(true);
  });

  describe("H12: going to Domains", () => {
    const withDomainsSection = () => {
      const section = document.createElement("section");
      section.id = "domains";
      section.scrollIntoView = vi.fn();
      document.body.appendChild(section);
      return section;
    };

    it("the 'Domains' link closes the dialog and scrolls the Domains section into view", async () => {
      const section = withDomainsSection();
      const { user, onOpenChange } = renderDialog();

      await user.click(screen.getByRole("button", { name: "Domains" }));

      expect(onOpenChange).toHaveBeenCalledWith(false);
      await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
      await waitFor(() =>
        expect(section.scrollIntoView).toHaveBeenCalledWith({ behavior: "smooth", block: "start" }),
      );
      section.remove();
    });

    it("'Go to Domains' in the empty state does the same", async () => {
      const section = withDomainsSection();
      const { user, onOpenChange } = renderDialog(repo(), []);

      await user.click(screen.getByRole("button", { name: "Go to Domains" }));

      expect(onOpenChange).toHaveBeenCalledWith(false);
      await waitFor(() => expect(section.scrollIntoView).toHaveBeenCalled());
      section.remove();
    });

    it("Cancel closes without scrolling", async () => {
      const section = withDomainsSection();
      const { user, onOpenChange } = renderDialog();

      await user.click(screen.getByRole("button", { name: "Cancel" }));

      expect(onOpenChange).toHaveBeenCalledWith(false);
      await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
      expect(section.scrollIntoView).not.toHaveBeenCalled();
      section.remove();
    });
  });
});
