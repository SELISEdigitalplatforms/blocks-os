import "@/modules/localization/i18n";
import { fireEvent, render, screen } from "@testing-library/react";
import { expect, it, vi } from "vitest";
import { WordPressPluginGuide } from "./wordpress-plugin-guide";

const { navigate } = vi.hoisted(() => ({ navigate: vi.fn() }));
vi.mock("react-router", () => ({ useNavigate: () => navigate }));
vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await import("@/modules/localization/test-utils/i18n-mock")).i18nMock,
  useScopedPath: () => (path: string) => `/app/project-id/${path}`,
}));

it("opens Integrations in the same app", () => {
  render(<WordPressPluginGuide />);
  fireEvent.click(screen.getByRole("button", { name: "Open Integrations in Blocks OS" }));
  expect(navigate).toHaveBeenCalledWith("/app/project-id/secret-management/integration");
});
