import "@/modules/localization/i18n";
import { act, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ExtensionGuides } from "./extension-guides";

const setClipboard = (value: unknown) =>
  Object.defineProperty(navigator, "clipboard", {
    value,
    configurable: true,
    writable: true,
  });

const { getRuntimeEnvMock } = vi.hoisted(() => ({
  getRuntimeEnvMock: vi.fn(),
}));

vi.mock("@/lib/runtime-env", () => ({
  getRuntimeEnv: getRuntimeEnvMock,
}));

describe("ExtensionGuides", () => {
  beforeEach(() => {
    getRuntimeEnvMock.mockImplementation((key: string) => {
      if (key === "BLOCKS_PUBLIC_API_BASE_URL") {
        return "https://runtime-api.example.com";
      }
      if (key === "BLOCKS_X_BLOCKS_KEY") {
        return "runtime-blocks-key";
      }
      return "";
    });
  });

  it("displays the API Base URL and X-Blocks-Key from runtime configuration", () => {
    render(<ExtensionGuides />);

    expect(screen.getByText("https://runtime-api.example.com")).toBeTruthy();
    expect(screen.getByText("runtime-blocks-key")).toBeTruthy();
    expect(getRuntimeEnvMock).toHaveBeenCalledWith("BLOCKS_PUBLIC_API_BASE_URL");
    expect(getRuntimeEnvMock).toHaveBeenCalledWith("BLOCKS_X_BLOCKS_KEY");
  });

  it("provides copyable JSON from runtime configuration", () => {
    render(<ExtensionGuides />);

    expect(
      screen.getByText(/"BLOCKS_PUBLIC_API_BASE_URL": "https:\/\/runtime-api\.example\.com"/),
    ).toBeTruthy();
    expect(screen.getByText(/"BLOCKS_X_BLOCKS_KEY": "runtime-blocks-key"/)).toBeTruthy();
  });

  it("does not show the curl runtime configuration card", () => {
    render(<ExtensionGuides />);

    expect(screen.queryByText("Get the runtime configuration with curl")).toBeNull();
    expect(screen.queryByText(/^curl /)).toBeNull();
    expect(screen.queryByRole("button", { name: "Copy Terminal command" })).toBeNull();
    expect(getRuntimeEnvMock).not.toHaveBeenCalledWith("BLOCKS_OS_BASE_URL");
  });

  it("offers a button to copy the Key Mode AI agent instructions", () => {
    render(<ExtensionGuides />);

    expect(screen.getByText("Key/Value Mode Integration")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Copy Key Mode instructions" })).toBeTruthy();
  });
});

describe("ExtensionGuides copy to clipboard", () => {
  const originalClipboard = Object.getOwnPropertyDescriptor(navigator, "clipboard");

  beforeEach(() => {
    getRuntimeEnvMock.mockImplementation((key: string) => {
      if (key === "BLOCKS_PUBLIC_API_BASE_URL") return "https://runtime-api.example.com";
      if (key === "BLOCKS_X_BLOCKS_KEY") return "runtime-blocks-key";
      return "";
    });
  });

  afterEach(() => {
    if (originalClipboard) {
      Object.defineProperty(navigator, "clipboard", originalClipboard);
    }
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  const copyButton = (label: string) => screen.getByRole("button", { name: `Copy ${label}` });

  it("writes the value with the clipboard api and marks the field copied", async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    setClipboard({ writeText });
    render(<ExtensionGuides />);

    fireEvent.click(copyButton("API Base URL"));

    await waitFor(() => expect(screen.getByText("Copied")).toBeTruthy());
    expect(writeText).toHaveBeenCalledWith("https://runtime-api.example.com");
  });

  it("clears the copied marker after the two second timeout", async () => {
    vi.useFakeTimers();
    try {
      const writeText = vi.fn().mockResolvedValue(undefined);
      setClipboard({ writeText });
      render(<ExtensionGuides />);

      fireEvent.click(copyButton("X-Blocks-Key"));
      // let the awaited writeText settle before the timer is asserted
      await act(async () => {});
      expect(screen.getByText("Copied")).toBeTruthy();

      await act(async () => {
        vi.advanceTimersByTime(2000);
      });

      expect(screen.queryByText("Copied")).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });

  it("falls back to execCommand when the clipboard api is unavailable", async () => {
    setClipboard(undefined);
    const execCommand = vi.fn().mockReturnValue(true);
    document.execCommand = execCommand as unknown as typeof document.execCommand;
    render(<ExtensionGuides />);

    fireEvent.click(copyButton("API Base URL"));

    await waitFor(() => expect(screen.getByText("Copied")).toBeTruthy());
    expect(execCommand).toHaveBeenCalledWith("copy");
    // the temporary textarea must not be left behind in the document
    expect(document.querySelector("textarea")).toBeNull();
  });

  it("leaves the field unmarked when the fallback copy command fails", async () => {
    setClipboard(undefined);
    document.execCommand = vi.fn().mockReturnValue(false) as unknown as typeof document.execCommand;
    render(<ExtensionGuides />);

    fireEvent.click(copyButton("API Base URL"));

    await waitFor(() => expect(document.querySelector("textarea")).toBeNull());
    expect(screen.queryByText("Copied")).toBeNull();
  });

  it("leaves the field unmarked when the clipboard api rejects", async () => {
    setClipboard({ writeText: vi.fn().mockRejectedValue(new Error("denied")) });
    render(<ExtensionGuides />);

    fireEvent.click(copyButton("API Base URL"));

    await act(async () => {});
    expect(screen.queryByText("Copied")).toBeNull();
  });
});

describe("ExtensionGuides setup-step screenshots (SPEC22)", () => {
  const PATH = "/assets/images/localization/extension-guide";
  const STEPS: {
    title: string;
    images: { file: string; alt: string; width: number; height: number }[];
  }[] = [
    {
      title: "Open Manage Instances",
      images: [
        {
          file: "guide_1.png",
          alt: "SELISE Blocks sign-in screen highlighting the Manage instances button",
          width: 708,
          height: 1394,
        },
      ],
    },
    {
      title: "Add a cloud instance",
      images: [
        {
          file: "guide_2.png",
          alt: "Manage Instances screen showing the Add Cloud Instance button",
          width: 708,
          height: 1396,
        },
      ],
    },
    {
      title: "Enter the instance details",
      images: [
        {
          file: "guide_3.png",
          alt: "Manual setup form with the instance name, version, API URL, and X-Blocks-Key fields",
          width: 696,
          height: 1350,
        },
        {
          file: "guide_4.png",
          alt: "JSON setup form for adding a Blocks OS V4 instance configuration",
          width: 698,
          height: 1380,
        },
      ],
    },
    {
      title: "Save and select the instance",
      images: [
        {
          file: "guide_5.png",
          alt: "Manage Instances screen showing saved Blocks Cloud and Blocks OS instances",
          width: 698,
          height: 1384,
        },
      ],
    },
    {
      title: "Sign in",
      images: [
        {
          file: "guide_6.png",
          alt: "SELISE Blocks sign-in screen with the instance selector open",
          width: 704,
          height: 1392,
        },
        {
          file: "guide_7.png",
          alt: "SELISE Blocks sign-in screen with a Blocks OS instance selected",
          width: 704,
          height: 1380,
        },
      ],
    },
  ];

  beforeEach(() => {
    getRuntimeEnvMock.mockReturnValue("");
  });

  // The trigger's accessible name starts with the step number ("2Open Manage Instances").
  const stepTrigger = (title: string) =>
    screen.getByRole("button", {
      name: (name) => /^\d+/.test(name) && name.replace(/^\d+\s*/, "") === title,
    });

  it("renders no screenshot while every step is collapsed (C2)", () => {
    render(<ExtensionGuides />);
    expect(document.querySelectorAll("img")).toHaveLength(0);
  });

  it.each(STEPS)(
    "shows the screenshots of '$title' from the new path with their real sizes (H1-H5, H8)",
    ({ title, images }) => {
      render(<ExtensionGuides />);
      fireEvent.click(stepTrigger(title));

      // Only this step is open, so every image in the page is one of its screenshots.
      const rendered = Array.from(document.querySelectorAll("img"));
      expect(rendered).toHaveLength(images.length);
      rendered.forEach((img, index) => {
        const expected = images[index];
        expect(img.getAttribute("src")).toBe(`${PATH}/${expected.file}`);
        expect(img.getAttribute("alt")).toBe(expected.alt);
        expect(img.getAttribute("width")).toBe(String(expected.width));
        expect(img.getAttribute("height")).toBe(String(expected.height));
        expect(img.tabIndex).toBe(-1);
      });
    },
  );

  it("shows no screenshot for 'Install the browser extension' (H10)", () => {
    render(<ExtensionGuides />);
    fireEvent.click(stepTrigger("Install the browser extension"));
    expect(document.querySelectorAll("img")).toHaveLength(0);
  });

  it("references only the new image path (C1, C5)", () => {
    render(<ExtensionGuides />);
    for (const { title } of STEPS) fireEvent.click(stepTrigger(title));
    const sources = Array.from(document.querySelectorAll("img")).map((img) =>
      img.getAttribute("src"),
    );
    expect(sources).toHaveLength(7);
    expect(sources.every((src) => src?.startsWith(`${PATH}/`))).toBe(true);
  });
});
