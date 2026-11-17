import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

const deletePolicy = vi.fn();
vi.mock("@/modules/data/data-gateway/hooks/use-configuration", () => ({
  useDeletePolicy: () => ({ mutateAsync: deletePolicy, isPending: false }),
}));

vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await vi.importActual<typeof import("@seliseblocks/genesis-os")>("@seliseblocks/genesis-os")),
  useProjectStore: () => ({ selectedProject: { tenantId: "t1" } }),
}));

import { SchemaAccessControlAccordion } from "@/modules/data/data-gateway/components/schema-access-control/schema-access-control-accordion";

const policy = {
  itemId: "p1",
  policyName: "Admins only",
  fieldNames: [],
  operation: 1,
  ruleGroup: {
    logicalOperator: 0,
    rules: [
      {
        leftSource: 0,
        leftOperand: "userId",
        operator: 0,
        rightSource: 2,
        rightOperand: "",
        staticValue: "abc",
      },
    ],
  },
} as unknown as Parameters<typeof SchemaAccessControlAccordion>[0]["policies"] extends
  | (infer T)[]
  | undefined
  ? T
  : never;

describe("SchemaAccessControlAccordion", () => {
  beforeEach(() => {
    deletePolicy.mockReset();
  });

  it("renders the empty message and Add control when there are no policies", async () => {
    const user = userEvent.setup();
    const onAddRuleSet = vi.fn();
    render(<SchemaAccessControlAccordion policies={[]} onAddRuleSet={onAddRuleSet} />);

    expect(
      screen.getByText(/No rule sets added yet/i),
    ).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: /Add/ }));
    expect(onAddRuleSet).toHaveBeenCalled();
  });

  // A three-column table did not survive the 328px inspector; it is a list.
  it("renders a row per policy with its rule count and match mode", () => {
    render(<SchemaAccessControlAccordion policies={[policy]} />);
    expect(screen.getByText("Admins only")).toBeInTheDocument();
    expect(screen.getByText("1 rule · match all")).toBeInTheDocument();
  });

  // The count used to live only in the reader's head; now it's on the label,
  // and the OR-across-sets rule is stated instead of assumed.
  it("shows the rule-set count and the any-set-matches banner once there is at least one", () => {
    render(<SchemaAccessControlAccordion policies={[policy]} />);
    expect(screen.getByText("Rule sets")).toBeInTheDocument();
    expect(screen.getByText("1")).toBeInTheDocument();
    expect(
      screen.getByText(/Access is granted when/),
    ).toBeInTheDocument();
  });

  it("hides the search and banner when there are no rule sets yet", () => {
    render(<SchemaAccessControlAccordion policies={[]} />);
    expect(screen.queryByPlaceholderText("Search rule sets")).not.toBeInTheDocument();
    expect(screen.queryByText(/Access is granted when/)).not.toBeInTheDocument();
  });

  it("expands a policy row to show the readable rule text", async () => {
    const user = userEvent.setup();
    render(<SchemaAccessControlAccordion policies={[policy]} />);

    await user.click(screen.getByText("Admins only"));
    expect(screen.getByText("Grants access when every rule must match:")).toBeInTheDocument();
    // The rule reads as a sentence rather than a dump of source labels.
    expect(screen.getByText(/the signed-in user's userId equals “abc”/)).toBeInTheDocument();
  });

  it("filters policies by the search box", async () => {
    const user = userEvent.setup();
    render(<SchemaAccessControlAccordion policies={[policy]} />);

    await user.type(screen.getByPlaceholderText("Search rule sets"), "zzz");
    expect(screen.getByText(/No rule sets match "zzz"/)).toBeInTheDocument();
    expect(screen.queryByText("Admins only")).not.toBeInTheDocument();
  });

  const openRowMenu = async (user: ReturnType<typeof userEvent.setup>) => {
    await user.click(screen.getByRole("button", { name: "Actions for Admins only" }));
  };

  it("edits a policy from the row menu", async () => {
    const user = userEvent.setup();
    const onEditPolicy = vi.fn();
    render(
      <SchemaAccessControlAccordion policies={[policy]} onEditPolicy={onEditPolicy} />,
    );

    await openRowMenu(user);
    await user.click(await screen.findByText("Edit"));
    expect(onEditPolicy).toHaveBeenCalledWith(policy);
  });

  it("deletes a policy after confirmation", async () => {
    const user = userEvent.setup();
    deletePolicy.mockResolvedValue({ isSuccess: true });
    render(<SchemaAccessControlAccordion policies={[policy]} />);

    await openRowMenu(user);
    await user.click(await screen.findByText("Delete"));
    expect(await screen.findByText("Delete the only rule set?")).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Delete" }));

    await waitFor(() =>
      expect(deletePolicy).toHaveBeenCalledWith({
        itemId: "p1",
        projectKey: "t1",
      }),
    );
  });

  // A delete's own cache invalidation can't target just this entity's list
  // (it only carries the deleted item's id, not which schema/field it was
  // on), so the accordion has to be told to refetch directly — otherwise the
  // deleted rule set keeps showing until something else happens to reload.
  it("tells its host to refetch once the delete actually succeeds", async () => {
    const user = userEvent.setup();
    deletePolicy.mockResolvedValue({ isSuccess: true });
    const onDeleteSuccess = vi.fn();
    render(<SchemaAccessControlAccordion policies={[policy]} onDeleteSuccess={onDeleteSuccess} />);

    await openRowMenu(user);
    await user.click(await screen.findByText("Delete"));
    await user.click(await screen.findByRole("button", { name: "Delete" }));

    await waitFor(() => expect(onDeleteSuccess).toHaveBeenCalledTimes(1));
  });

  it("handles a failed policy deletion", async () => {
    const user = userEvent.setup();
    deletePolicy.mockResolvedValue({ isSuccess: false, errors: ["no"] });
    const onDeleteSuccess = vi.fn();
    const onDeleteError = vi.fn();
    render(
      <SchemaAccessControlAccordion
        policies={[policy]}
        onDeleteSuccess={onDeleteSuccess}
        onDeleteError={onDeleteError}
      />,
    );

    await openRowMenu(user);
    await user.click(await screen.findByText("Delete"));
    await user.click(await screen.findByRole("button", { name: "Delete" }));

    await waitFor(() => expect(deletePolicy).toHaveBeenCalled());
    await waitFor(() =>
      expect(screen.queryByText("Delete the only rule set?")).not.toBeInTheDocument(),
    );
    // Nothing to refetch — the delete didn't actually go through — and the
    // failure is reported through the same channel a save failure would use.
    expect(onDeleteSuccess).not.toHaveBeenCalled();
    expect(onDeleteError).toHaveBeenCalledWith(["no"]);
  });

  it("handles a thrown error during policy deletion", async () => {
    const user = userEvent.setup();
    deletePolicy.mockRejectedValue(new Error("boom"));
    const onDeleteSuccess = vi.fn();
    const onDeleteError = vi.fn();
    render(
      <SchemaAccessControlAccordion
        policies={[policy]}
        onDeleteSuccess={onDeleteSuccess}
        onDeleteError={onDeleteError}
      />,
    );

    await openRowMenu(user);
    await user.click(await screen.findByText("Delete"));
    await user.click(await screen.findByRole("button", { name: "Delete" }));

    await waitFor(() => expect(deletePolicy).toHaveBeenCalled());
    expect(onDeleteSuccess).not.toHaveBeenCalled();
    expect(onDeleteError).toHaveBeenCalledWith(expect.any(Error));
  });

  it("dismisses the delete confirmation without deleting", async () => {
    const user = userEvent.setup();
    render(<SchemaAccessControlAccordion policies={[policy]} />);

    await openRowMenu(user);
    await user.click(await screen.findByText("Delete"));
    expect(await screen.findByText("Delete the only rule set?")).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Cancel" }));
    await waitFor(() =>
      expect(screen.queryByText("Delete the only rule set?")).not.toBeInTheDocument(),
    );
    expect(deletePolicy).not.toHaveBeenCalled();
  });

  /**
   * Custom grants only what its rule sets allow, so deleting the last one
   * turns the schema into a lockout. The tier footer refuses to save into
   * that state; a delete reaches it from the other side, with the tier
   * already saved, so it used to happen silently.
   */
  describe("deleting the last rule set", () => {
    const second = {
      ...policy,
      itemId: "p2",
      policyName: "Support override",
    } as typeof policy;

    it("warns that nothing will be left granting access", async () => {
      const user = userEvent.setup();
      render(<SchemaAccessControlAccordion policies={[policy]} />);

      await openRowMenu(user);
      await user.click(await screen.findByText("Delete"));

      expect(
        await screen.findByText("This leaves access with nobody"),
      ).toBeInTheDocument();
      expect(
        screen.getByText(/Choose a different access level if you meant to open it up/),
      ).toBeInTheDocument();
    });

    // Deliberately still possible — clearing the rules out on the way to
    // another tier is a legitimate thing to want.
    it("still lets the delete through", async () => {
      const user = userEvent.setup();
      deletePolicy.mockResolvedValue({ isSuccess: true });
      render(<SchemaAccessControlAccordion policies={[policy]} />);

      await openRowMenu(user);
      await user.click(await screen.findByText("Delete"));
      await user.click(screen.getByRole("button", { name: "Delete" }));

      await waitFor(() =>
        expect(deletePolicy).toHaveBeenCalledWith({ itemId: "p1", projectKey: "t1" }),
      );
    });

    it("stays quiet when other rule sets remain", async () => {
      const user = userEvent.setup();
      render(<SchemaAccessControlAccordion policies={[policy, second]} />);

      await openRowMenu(user);
      await user.click(await screen.findByText("Delete"));

      expect(await screen.findByText("Delete rule set?")).toBeInTheDocument();
      expect(
        screen.queryByText("This leaves access with nobody"),
      ).not.toBeInTheDocument();
    });

    // A search that hides the others does not make this the last one.
    it("counts every rule set, not just the ones matching the search", async () => {
      const user = userEvent.setup();
      render(<SchemaAccessControlAccordion policies={[policy, second]} />);

      await user.type(screen.getByPlaceholderText("Search rule sets"), "Admins");
      await openRowMenu(user);
      await user.click(await screen.findByText("Delete"));

      expect(await screen.findByText("Delete rule set?")).toBeInTheDocument();
      expect(
        screen.queryByText("This leaves access with nobody"),
      ).not.toBeInTheDocument();
    });
  });

  describe("rule sets with nested groups", () => {
    const staticRule = (leftOperand: string, staticValue: string) => ({
      leftSource: 1,
      leftOperand,
      operator: 0,
      rightSource: 2,
      rightOperand: "",
      staticValue,
    });
    const nestedPolicy = {
      ...policy,
      policyName: "Open orders",
      ruleGroup: {
        logicalOperator: 0,
        rules: [],
        nestedGroups: [
          { logicalOperator: 1, rules: [staticRule("Status", "Active"), staticRule("Status", "Pending")], nestedGroups: [] },
          { logicalOperator: 1, rules: [staticRule("Region", "EU")], nestedGroups: [] },
        ],
      },
    } as unknown as typeof policy;

    it("counts rules across every group and mentions the groups", () => {
      render(<SchemaAccessControlAccordion policies={[nestedPolicy]} />);
      expect(screen.getByText(/3 rules · 2 groups · match all/)).toBeInTheDocument();
    });

    it("leaves a flat rule set's summary as it was, with no group count", () => {
      render(<SchemaAccessControlAccordion policies={[policy]} />);
      expect(screen.getByText("1 rule · match all")).toBeInTheDocument();
      expect(screen.queryByText(/group/)).not.toBeInTheDocument();
    });

    it("expands to read the groups as indented blocks", async () => {
      const user = userEvent.setup();
      render(<SchemaAccessControlAccordion policies={[nestedPolicy]} />);

      await user.click(screen.getByText("Open orders"));

      expect(screen.getAllByText("any of:")).toHaveLength(2);
      // A group's rules sit one indent in from the group line itself.
      expect(screen.getAllByText(/Status/)).toHaveLength(2);
      expect(screen.getByText(/Region/).closest("li")).toHaveStyle({ paddingLeft: "18px" });
      expect(screen.getAllByText("any of:")[0].closest("li")).toHaveStyle({ paddingLeft: "0px" });
    });
  });
});
