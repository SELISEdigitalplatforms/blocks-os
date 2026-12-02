/**
 * The six workbench color themes (VS Code's Light+, Dark+, Solarized Light, Monokai, High Contrast Light and Dark).
 * One token set per theme feeds both the workbench CSS variables (`--vs-*`) and the Monaco theme, so the editor and the
 * frame around it never disagree. Only the workbench uses these; the page around it keeps the OS tokens.
 */

export type ThemeId = "light" | "dark" | "sol" | "monokai" | "hcl" | "hcd";
export type ThemeGroup = "light" | "dark" | "contrast";
type MonacoBase = "vs" | "vs-dark" | "hc-light" | "hc-black";

/** Workbench colors: each key becomes `--vs-<kebab-key>`. */
export interface IThemeColors {
  bg: string;
  fg: string;
  ui: string;
  ui2: string;
  side: string;
  title: string;
  tabbar: string;
  tab: string;
  tabFg: string;
  tabAct: string;
  tabActFg: string;
  border: string;
  pborder: string;
  hover: string;
  sel: string;
  focus: string;
  lineno: string;
  linenoAct: string;
  curline: string;
  guide: string;
  tguide: string;
  input: string;
  inputB: string;
  ph: string;
  btn: string;
  btnH: string;
  btnFg: string;
  badge: string;
  badgeFg: string;
  status: string;
  statusFg: string;
  widget: string;
  widgetB: string;
  shadow: string;
  mod: string;
  add: string;
  conf: string;
  err: string;
  warn: string;
  info: string;
  ok: string;
  link: string;
  ts: string;
  accent: string;
  act: string;
  actFg: string;
  actB: string;
}

/** Syntax colors (keywords, strings, …) for Monaco's token rules. */
export interface ISyntaxColors {
  fg: string;
  kw: string;
  ctl: string;
  str: string;
  num: string;
  com: string;
  fn: string;
  vari: string;
  type: string;
  key: string;
}

export interface IWorkbenchTheme {
  id: ThemeId;
  label: string;
  /** Short note next to the name in the picker ("default light"), as an i18n key. */
  noteKey?: string;
  group: ThemeGroup;
  monacoBase: MonacoBase;
  colors: IThemeColors;
  syntax: ISyntaxColors;
  /** Four colors for the picker's swatch. */
  swatch: [string, string, string, string];
}

const LIGHT: IThemeColors = {
  bg: "#ffffff", fg: "#000000", ui: "#3b3b3b", ui2: "#717171", side: "#f3f3f3", title: "#6f6f6f",
  tabbar: "#f3f3f3", tab: "#ececec", tabFg: "#8e8e8e", tabAct: "#ffffff", tabActFg: "#333333",
  border: "#e5e5e5", pborder: "rgba(128,128,128,.35)", hover: "#e8e8e8", sel: "#e4e6f1", focus: "#0090f1",
  lineno: "#237893", linenoAct: "#0b216f", curline: "#eeeeee", guide: "#d3d3d3", tguide: "rgba(169,169,169,.6)",
  input: "#ffffff", inputB: "#cecece", ph: "#767676", btn: "#007acc", btnH: "#0062a3", btnFg: "#ffffff",
  badge: "#c4c4c4", badgeFg: "#333333", status: "#007acc", statusFg: "#ffffff",
  widget: "#f3f3f3", widgetB: "#c8c8c8", shadow: "rgba(0,0,0,.16)",
  mod: "#895503", add: "#007100", conf: "#ad0707", err: "#e51400", warn: "#bf8803", info: "#1a85ff", ok: "#388a34",
  link: "#006ab1", ts: "#3178c6", accent: "#005fb8", act: "#f8f8f8", actFg: "#1f1f1f", actB: "#e5e5e5",
};

const DARK: IThemeColors = {
  bg: "#1e1e1e", fg: "#d4d4d4", ui: "#cccccc", ui2: "#9d9d9d", side: "#252526", title: "#bbbbbb",
  tabbar: "#252526", tab: "#2d2d2d", tabFg: "#969696", tabAct: "#1e1e1e", tabActFg: "#ffffff",
  border: "#333333", pborder: "rgba(128,128,128,.35)", hover: "#2a2d2e", sel: "#37373d", focus: "#007fd4",
  lineno: "#858585", linenoAct: "#c6c6c6", curline: "#282828", guide: "#404040", tguide: "#585858",
  input: "#3c3c3c", inputB: "#3c3c3c", ph: "#a6a6a6", btn: "#0e639c", btnH: "#1177bb", btnFg: "#ffffff",
  badge: "#4d4d4d", badgeFg: "#ffffff", status: "#007acc", statusFg: "#ffffff",
  widget: "#252526", widgetB: "#454545", shadow: "rgba(0,0,0,.45)",
  mod: "#e2c08d", add: "#73c991", conf: "#e4676b", err: "#f14c4c", warn: "#cca700", info: "#3794ff", ok: "#89d185",
  link: "#3794ff", ts: "#4d9fe0", accent: "#0078d4", act: "#333333", actFg: "#ffffff", actB: "#333333",
};

const LIGHT_SYNTAX: ISyntaxColors = {
  fg: "#000000", kw: "#0000ff", ctl: "#af00db", str: "#a31515", num: "#098658", com: "#008000",
  fn: "#795e26", vari: "#001080", type: "#267f99", key: "#0451a5",
};

const DARK_SYNTAX: ISyntaxColors = {
  fg: "#d4d4d4", kw: "#569cd6", ctl: "#c586c0", str: "#ce9178", num: "#b5cea8", com: "#6a9955",
  fn: "#dcdcaa", vari: "#9cdcfe", type: "#4ec9b0", key: "#9cdcfe",
};

export const THEMES: readonly IWorkbenchTheme[] = [
  {
    id: "light", label: "Light+", noteKey: "WORKBENCH.THEME_DEFAULT_LIGHT", group: "light", monacoBase: "vs",
    colors: LIGHT, syntax: LIGHT_SYNTAX, swatch: ["#ffffff", "#f3f3f3", "#0000ff", "#a31515"],
  },
  {
    id: "sol", label: "Solarized Light", group: "light", monacoBase: "vs",
    colors: {
      ...LIGHT, bg: "#fdf6e3", fg: "#657b83", ui: "#586e75", ui2: "#839496", side: "#eee8d5", title: "#586e75",
      tabbar: "#eee8d5", tab: "#ddd6c1", tabFg: "#839496", tabAct: "#fdf6e3", tabActFg: "#333333", border: "#ddd6c1",
      hover: "#e4dcc6", sel: "#dfca88", focus: "#b58900", lineno: "#9ca8a6", linenoAct: "#567983", curline: "#eee8d5",
      guide: "#d8d0bb", tguide: "#c8bfa6", input: "#ddd6c1", inputB: "#d3cbb7", ph: "#93a1a1", btn: "#ac9d57",
      btnH: "#8f8146", badge: "#b58900", badgeFg: "#ffffff", status: "#eee8d5", statusFg: "#586e75",
      widget: "#eee8d5", widgetB: "#d3cbb7", accent: "#b58900", link: "#268bd2", act: "#ddd6c1", actFg: "#584c27", actB: "#d3cbb7",
    },
    syntax: {
      fg: "#657b83", kw: "#859900", ctl: "#859900", str: "#2aa198", num: "#d33682", com: "#93a1a1",
      fn: "#268bd2", vari: "#268bd2", type: "#cb4b16", key: "#268bd2",
    },
    swatch: ["#fdf6e3", "#eee8d5", "#859900", "#2aa198"],
  },
  {
    id: "dark", label: "Dark+", noteKey: "WORKBENCH.THEME_DEFAULT_DARK", group: "dark", monacoBase: "vs-dark",
    colors: DARK, syntax: DARK_SYNTAX, swatch: ["#1e1e1e", "#252526", "#569cd6", "#ce9178"],
  },
  {
    id: "monokai", label: "Monokai", group: "dark", monacoBase: "vs-dark",
    colors: {
      ...DARK, bg: "#272822", fg: "#f8f8f2", ui: "#f8f8f2", ui2: "#a59f85", side: "#1e1f1c", title: "#cccccc",
      tabbar: "#1e1f1c", tab: "#34352f", tabFg: "#ccccc7", tabAct: "#272822", tabActFg: "#ffffff", border: "#414339",
      hover: "#3e3d32", sel: "#414339", focus: "#99947c", lineno: "#90908a", linenoAct: "#c2c2bf", curline: "#3e3d32",
      guide: "#464741", tguide: "#5d5e56", input: "#414339", inputB: "#414339", ph: "#a59f85", btn: "#75715e",
      btnH: "#8a856f", badge: "#75715e", badgeFg: "#f8f8f2", status: "#414339", statusFg: "#ffffff",
      widget: "#1e1f1c", widgetB: "#75715e", accent: "#f92672", mod: "#e2e22e", add: "#a6e22e", err: "#f92672",
      warn: "#e6db74", info: "#66d9ef", ok: "#a6e22e", link: "#66d9ef", act: "#272822", actFg: "#f8f8f2", actB: "#414339",
    },
    syntax: {
      fg: "#f8f8f2", kw: "#66d9ef", ctl: "#f92672", str: "#e6db74", num: "#ae81ff", com: "#88846f",
      fn: "#a6e22e", vari: "#f8f8f2", type: "#66d9ef", key: "#f92672",
    },
    swatch: ["#272822", "#f92672", "#a6e22e", "#e6db74"],
  },
  {
    id: "hcl", label: "High Contrast Light", group: "contrast", monacoBase: "hc-light",
    colors: {
      ...LIGHT, fg: "#292929", ui: "#292929", ui2: "#4d4d4d", side: "#ffffff", title: "#292929", tabbar: "#ffffff",
      tab: "#ffffff", tabFg: "#4d4d4d", tabAct: "#ffffff", tabActFg: "#292929", border: "#0f4a85", pborder: "#0f4a85",
      hover: "#eef3f8", sel: "#ffffff", focus: "#006bbd", lineno: "#292929", linenoAct: "#006bbd", curline: "#0f4a85",
      guide: "#a5a5a5", tguide: "#0f4a85", inputB: "#0f4a85", ph: "#5e5e5e", btn: "#0f4a85", btnH: "#0b3561",
      badge: "#0f4a85", badgeFg: "#ffffff", status: "#ffffff", statusFg: "#292929", widget: "#ffffff", widgetB: "#0f4a85",
      accent: "#b5200d", add: "#374e06", err: "#b5200d", warn: "#895503", info: "#0f4a85", ok: "#374e06", link: "#0f4a85",
      act: "#ffffff", actFg: "#292929", actB: "#0f4a85",
    },
    syntax: {
      fg: "#292929", kw: "#0f4a85", ctl: "#b5200d", str: "#0f4a85", num: "#096d48", com: "#515151",
      fn: "#5e2cbc", vari: "#001080", type: "#185e73", key: "#001080",
    },
    swatch: ["#ffffff", "#0f4a85", "#b5200d", "#292929"],
  },
  {
    id: "hcd", label: "High Contrast Dark", group: "contrast", monacoBase: "hc-black",
    colors: {
      ...DARK, bg: "#000000", fg: "#ffffff", ui: "#ffffff", ui2: "#d0d0d0", side: "#000000", title: "#ffffff",
      tabbar: "#000000", tab: "#000000", tabFg: "#d0d0d0", tabAct: "#000000", tabActFg: "#ffffff", border: "#6fc3df",
      pborder: "#6fc3df", hover: "#101820", sel: "#000000", focus: "#f38518", lineno: "#ffffff", linenoAct: "#f38518",
      curline: "#f38518", guide: "#7a7a7a", tguide: "#6fc3df", input: "#000000", inputB: "#6fc3df", ph: "#c0c0c0",
      badge: "#000000", badgeFg: "#ffffff", status: "#000000", statusFg: "#ffffff", widget: "#0c141f", widgetB: "#6fc3df",
      accent: "#f38518", add: "#a1e3ad", err: "#f48771", warn: "#ffd370", info: "#6fc3df", link: "#21a6ff",
      act: "#000000", actFg: "#ffffff", actB: "#6fc3df",
    },
    syntax: { ...DARK_SYNTAX, fg: "#ffffff", com: "#7ca668" },
    swatch: ["#000000", "#6fc3df", "#f38518", "#ffffff"],
  },
];

export const DEFAULT_THEME: ThemeId = "light";
const THEME_IDS = new Set<string>(THEMES.map((theme) => theme.id));

export const isThemeId = (value: unknown): value is ThemeId => typeof value === "string" && THEME_IDS.has(value);

export const themeById = (id: ThemeId): IWorkbenchTheme => THEMES.find((theme) => theme.id === id) ?? THEMES[0];

/** The theme in use: with "Follow system theme" on, Light+ by day and Dark+ when the computer is in dark mode. */
export const effectiveTheme = (chosen: ThemeId, followSystem: boolean, systemDark: boolean): ThemeId => {
  if (!followSystem) return chosen;
  return systemDark ? "dark" : "light";
};

const kebab = (key: string) => key.replaceAll(/[A-Z]/g, (letter) => `-${letter.toLowerCase()}`);

/** The theme as CSS variables for the workbench root (`--vs-bg`, `--vs-tab-act-fg`, …). */
export const themeCssVars = (theme: IWorkbenchTheme): Record<string, string> =>
  Object.fromEntries(Object.entries(theme.colors).map(([key, value]) => [`--vs-${kebab(key)}`, value]));

/** Monaco's theme name for a workbench theme. */
export const monacoThemeName = (id: ThemeId) => `blocks-wb-${id}`;

const hex = (color: string) => color.replace("#", "");

/** Monaco theme data: the base theme plus the token colors and editor colors of this theme. */
export const monacoThemeData = (theme: IWorkbenchTheme) => {
  const { syntax: s, colors: c } = theme;
  return {
    base: theme.monacoBase,
    inherit: true,
    rules: [
      { token: "", foreground: hex(s.fg) },
      { token: "keyword", foreground: hex(s.kw), fontStyle: theme.id === "monokai" ? "italic" : "" },
      { token: "string", foreground: hex(s.str) },
      { token: "string.escape", foreground: hex(s.ctl) },
      { token: "number", foreground: hex(s.num) },
      { token: "comment", foreground: hex(s.com) },
      { token: "regexp", foreground: hex(s.str) },
      { token: "type", foreground: hex(s.type) },
      { token: "type.identifier", foreground: hex(s.type) },
      { token: "identifier", foreground: hex(s.vari) },
      { token: "delimiter", foreground: hex(s.fg) },
      { token: "string.key.json", foreground: hex(s.key) },
      { token: "string.value.json", foreground: hex(s.str) },
    ],
    colors: {
      "editor.background": c.bg,
      "editor.foreground": s.fg,
      "editorLineNumber.foreground": c.lineno,
      "editorLineNumber.activeForeground": c.linenoAct,
      "editor.lineHighlightBorder": c.curline,
      "editorIndentGuide.background1": c.guide,
      "editorCursor.foreground": s.fg,
      "editorWidget.background": c.widget,
      "editorWidget.border": c.widgetB,
      "editorGutter.background": c.bg,
      "minimap.background": c.bg,
    },
  };
};
