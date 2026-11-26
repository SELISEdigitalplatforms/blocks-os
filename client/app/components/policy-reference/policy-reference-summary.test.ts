import { describe, expect, it } from "vitest";

import type { PolicyReference, PolicyReferenceRule } from "@/components/policy-reference/policy-reference.model";
import {
  compactPolicyReference,
  policyReferenceNoteText,
  policyReferenceSentence,
  summarizePolicyReference,
  summarizeWhere,
} from "@/components/policy-reference/policy-reference-summary";

const whereAuth = (field: string, auth: string, operator = 0): PolicyReferenceRule => ({
  leftSource: 1,
  leftOperand: field,
  operator,
  rightSource: 0,
  rightOperand: auth,
  rightOperands: [],
  staticValue: null,
});

const whereFixed = (field: string, value: string | null, operator = 0): PolicyReferenceRule => ({
  leftSource: 1,
  leftOperand: field,
  operator,
  rightSource: 2,
  rightOperand: "",
  rightOperands: [],
  staticValue: value,
});

const myDepartment: PolicyReference = {
  schemaName: "Employee",
  fieldName: "DepartmentId",
  filter: { logicalOperator: 0, rules: [whereAuth("UserId", "userId")], nestedGroups: [] },
};

describe("summarizePolicyReference", () => {
  it("reads an exists-in rule with its WHERE box", () => {
    expect(summarizePolicyReference("DepartmentId", "EXISTS_IN", myDepartment)).toBe(
      "DepartmentId is an Employee DepartmentId where UserId is the current user",
    );
  });

  it("reads a doesn't-exist-in rule with its WHERE box", () => {
    expect(summarizePolicyReference("DepartmentId", "NOT_EXISTS_IN", myDepartment)).toBe(
      "DepartmentId is not any Employee DepartmentId where UserId is the current user",
    );
  });

  it("leaves out the WHERE clause when there is no filter, and picks a or an", () => {
    expect(summarizePolicyReference("OwnerId", "EXISTS_IN", { schemaName: "User", fieldName: "ItemId" })).toBe(
      "OwnerId is a User ItemId",
    );
    expect(
      summarizePolicyReference("OrderId", "EXISTS_IN", {
        schemaName: "Order",
        fieldName: "ItemId",
        filter: { logicalOperator: 0, rules: [], nestedGroups: [] },
      }),
    ).toBe("OrderId is an Order ItemId");
  });

  it("reads the same from the Identity and Access editor's namespace", () => {
    expect(summarizePolicyReference("DepartmentId", "NOT_EXISTS_IN", myDepartment, "os.idp.gateway")).toBe(
      "DepartmentId is not any Employee DepartmentId where UserId is the current user",
    );
    expect(policyReferenceNoteText(myDepartment, "os.idp.gateway")).toBe(policyReferenceNoteText(myDepartment));
  });

  it("reads a missing target field as ItemId", () => {
    expect(summarizePolicyReference("RoleId", "NOT_EXISTS_IN", { schemaName: "Role", fieldName: "" })).toBe(
      "RoleId is not any Role ItemId",
    );
  });
});

describe("summarizeWhere", () => {
  it("phrases every kind of right side the way the access lines do", () => {
    expect(summarizeWhere({ logicalOperator: 0, rules: [whereAuth("ManagerId", "userId", 1)], nestedGroups: [] })).toBe(
      "ManagerId is not the current user",
    );
    expect(summarizeWhere({ logicalOperator: 0, rules: [whereAuth("Mail", "email")], nestedGroups: [] })).toBe(
      "Mail is the current user's Email",
    );
    expect(summarizeWhere({ logicalOperator: 0, rules: [whereAuth("Role", "roles", 8)], nestedGroups: [] })).toBe(
      "Role is in the current user's Roles",
    );
    expect(summarizeWhere({ logicalOperator: 0, rules: [whereFixed("Status", "Active")], nestedGroups: [] })).toBe(
      "Status equals “Active”",
    );
    expect(summarizeWhere({ logicalOperator: 0, rules: [whereFixed("Level", "1, 2", 8)], nestedGroups: [] })).toBe(
      "Level is in “1” or “2”",
    );
    expect(summarizeWhere({ logicalOperator: 0, rules: [whereFixed("EndDate", null, 12)], nestedGroups: [] })).toBe(
      "EndDate is null",
    );
  });

  it("says a record field on the right side as stored, not as an empty value", () => {
    const rule: PolicyReferenceRule = { ...whereAuth("UserId", "OwnerId"), rightSource: 1 };
    expect(summarizeWhere({ logicalOperator: 0, rules: [rule], nestedGroups: [] })).toBe("UserId equals the record's OwnerId");
  });

  it("joins conditions with the group's and / or, nested groups in brackets", () => {
    expect(
      summarizeWhere({
        logicalOperator: 0,
        rules: [whereAuth("UserId", "userId")],
        nestedGroups: [
          {
            logicalOperator: 1,
            rules: [whereFixed("Status", "Active"), whereFixed("Status", "Leave")],
            nestedGroups: [],
          },
        ],
      }),
    ).toBe("UserId is the current user and (Status equals “Active” or Status equals “Leave”)");
  });
});

describe("policyReferenceNoteText", () => {
  it("is the exact note copy, with the WHERE fields then the target field", () => {
    expect(policyReferenceNoteText(myDepartment)).toBe(
      "This rule looks up Employee once per request. Employee's own access rules aren't applied to that lookup, and only matching values are collected. If the lookup finds more than 5,000 values, or Employee or a field it uses is deleted or renamed, this rule gives no access. To keep it fast, add an index on Employee over UserId, DepartmentId.",
    );
  });
});

describe("policyReferenceSentence", () => {
  it("says an exists-in rule with a WHERE box, with a / an before the schema", () => {
    expect(policyReferenceSentence("Attendance", "EmployeeId", "EXISTS_IN", { ...myDepartment, fieldName: "ItemId" })).toBe(
      "Allows Attendance rows whose EmployeeId is the ItemId of an Employee where UserId is the current user.",
    );
    expect(
      policyReferenceSentence("Order", "DepartmentId", "EXISTS_IN", { schemaName: "Department", fieldName: "", filter: myDepartment.filter }),
    ).toBe("Allows Order rows whose DepartmentId is the ItemId of a Department where UserId is the current user.");
  });

  it("says a rule with no WHERE box, and a doesn't-exist rule", () => {
    expect(policyReferenceSentence("Order", "DepartmentId", "EXISTS_IN", { schemaName: "Department", fieldName: "Code" })).toBe(
      "Allows Order rows whose DepartmentId is the Code of any Department.",
    );
    expect(policyReferenceSentence("Order", "DepartmentId", "NOT_EXISTS_IN", myDepartment)).toBe(
      "Allows Order rows whose DepartmentId isn't the DepartmentId of any Employee where UserId is the current user.",
    );
  });

  it("reads the same from the Identity and Access editor's texts", () => {
    expect(policyReferenceSentence("User", "ItemId", "EXISTS_IN", myDepartment, "os.idp.gateway")).toBe(
      policyReferenceSentence("User", "ItemId", "EXISTS_IN", myDepartment),
    );
  });
});

describe("compactPolicyReference", () => {
  it("writes the rule on one line for the rule set list", () => {
    expect(compactPolicyReference("EmployeeId", "EXISTS_IN", { schemaName: "Employee", fieldName: "ItemId", filter: {
      logicalOperator: 0,
      rules: [whereAuth("ResourceManagerId", "userId")],
      nestedGroups: [],
    } })).toBe("EmployeeId exists in Employee.ItemId where ResourceManagerId = your UserId");
  });

  it("writes fixed values, other operators and groups", () => {
    expect(
      compactPolicyReference("DepartmentId", "NOT_EXISTS_IN", {
        schemaName: "Department",
        fieldName: "",
        filter: {
          logicalOperator: 0,
          rules: [whereFixed("Status", "Active", 1), whereFixed("Closed", null, 12)],
          nestedGroups: [{ logicalOperator: 1, rules: [whereAuth("Owner", "email"), whereFixed("Code", "a, b", 8)], nestedGroups: [] }],
        },
      }),
    ).toBe("DepartmentId doesn't exist in Department.ItemId where Status ≠ “Active” and Closed is null and (Owner = your Email or Code is in “a” or “b”)");
  });

  it("is the field and target alone with no WHERE box", () => {
    expect(compactPolicyReference("OwnerId", "EXISTS_IN", { schemaName: "User", fieldName: "ItemId" }, "os.idp.gateway")).toBe(
      "OwnerId exists in User.ItemId",
    );
  });
});
