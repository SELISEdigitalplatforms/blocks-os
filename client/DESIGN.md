# Blocks OS client design guide

The design guide for the Blocks OS console client. Read it before building or restyling any
screen. It describes the **frosted** look the console shares with Blocks One (the console's own
guide is `client/vendor/app-kit/DESIGN.md` in `blocks-console`), as it is implemented here, so a
new page looks like it belongs without re-deciding spacing, surfaces or loading states.

**The rule:** a new page, table, field, tab bar or loading state follows the patterns below
unless the request explicitly says otherwise. If a request conflicts with this guide, say so and
ask rather than silently picking one. If a deviation is meant to become the new default, update
this file in the same change.

Paths are relative to `client/app/`.

## The frosted look in one paragraph

Pages sit on dotted notebook paper. Cards and tables are clear glass over it (a light white tint,
just enough blur to soften the dots). Fields and option cards are solid white so typing stays
crisp. Menus, tooltips and dialogs are frosted (heavier blur, near-solid). Text keeps the normal
tokens. Without `backdrop-filter`, or with reduced transparency, glass falls back to a solid card.

## Where the look comes from

| File | What it holds |
|---|---|
| `styles/globals.css` | Tokens, the `frost-backdrop` / `frost-card` / `frost-pop` / `frost-bar` utilities, modal glass (`.modal-glass`), glass outline buttons, option cards, read-only field tiles, glass empty states, the shared thin scrollbar |
| `pages/console/console.css` | The `.os-console` scope: dotted paper on `.os-console.frost-backdrop`, kit cards (`.bg-card.shadow-surface-ring`) and tables to glass, skeleton tint, field tokens (`--glass-field`) |
| `styles/frost-pages.css` | The `.os-frost-pages` scope for list layouts: OS `Card`s and `border bg-card` panels to glass, nested glass flattened, table labels, sticky headers, white bordered boxes, cards that open with a table |
| `layouts/project-overview/project.css` | The `.os-project-shell` scope (radius, hairline ring) and frosted dialogs while a shell is mounted |

You rarely add CSS for a page. Put the page in a **frame** and the scopes do the rest.

## Frames: give every page one

A routed page renders inside one of these, never a bare `<main className="p-6">`:

| Frame | Used by |
|---|---|
| `pages/secret-management/secret-management.tsx` (layout) | `/secret-management/*` |
| `cross-modules/idp/authentication/pages/authentication-config/authentication-config.tsx` (layout) | `/iam/*` |
| `modules/data/components/data-gateway-frame.tsx` (`DataGatewayFrame`) | `/data-gateway/*`, `/storage/*` |
| `layouts/project-overview/project-shell.tsx` | `/app/project/:tenantGroupId/*` |
| `pages/dashboard/dashboard-overview.tsx` (`OverviewFrame`) | `/dashboard` |

A frame's root carries `os-console os-frost-pages frost-backdrop frost-scope` plus the page
padding (`px-5 pb-8 pt-5 sm:px-8 lg:pb-10 lg:pt-6`) and imports the three stylesheets.
`DataGatewayFrame` takes `fill` (full height for pages that scroll themselves), `title`
(override) and `titleSuffix` (e.g. the endpoint chip).

The `/app/:itemId/*` shell is `routes/scoped-dashboard-route.tsx` → `layouts/app-shell/app-shell.tsx`
(Blocks One's grouped sidebar, breadcrumb top bar, ⌘K palette). It provides the sidebar sections
through `NavSectionsContext`.

## Foundations

### Tokens, never raw colours

Use the semantic Tailwind names (`bg-card`, `text-high-emphasis`, `text-muted-foreground`,
`bg-surface-warm`, `border-border`, `primary`, the `-soft` / `-ink` status pairs). No raw palette
colours (`gray-400`, `indigo-500`) or hex in new code.

Glass tokens (full colours, never `hsl(var(--x))`): `--glass`, `--glass-solid`, `--glass-pop`,
`--glass-field`, `--frost-divider`, `--frost-muted`, `--frost-chip`, `--frost-skeleton`,
`--frost-ring`, `--frost-ring-raised`; modals use `--modal-glass`, `--modal-field`,
`--modal-divider`. Every token is defined for light and dark.

Tailwind 4 resolves `--color-*` aliases at `:root`. A scope that overrides `--border` or
`--muted-foreground` must re-declare the matching `--color-*` alias there too (see
`console.css`), or the override never reaches utilities.

### Radius, type, motion

- **Radius:** 8px (`rounded-sm`) for cards, fields, buttons, rows, tiles; pills `rounded-full`.
  The explorer panels on data access and the data gateway are 12px (`rounded-md`); a glass card
  opts in with `frost-card rounded-md`. Don't use `rounded-lg` / `rounded-xl` out of habit.
- **Type:**

  | Role | Classes |
  |---|---|
  | Page title | `text-xl sm:text-2xl font-semibold tracking-tight text-high-emphasis` |
  | Page description | `text-sm text-muted-foreground` |
  | Section heading | `text-[13px] font-bold uppercase tracking-[0.06em] text-high-emphasis` |
  | Table column label | `text-[11px] font-semibold uppercase tracking-[0.08em] text-primary` |
  | Row primary value | `text-[13px] font-medium text-high-emphasis` |

- **Motion:** quiet; honour `prefers-reduced-motion`. Skeletons breathe; nothing bounces.

## Page header

Every routed page names itself with a title and a one-line description, as on
`/secret-management`:

- **`RoutePageHeader`** (`components/route-page-header/route-page-header.tsx`): renders
  `PageHeader` with the name and description of the **sidebar entry** for the current route, so
  pages are named the way the navigation names them. Props: `title` / `description` overrides,
  `actions`, `titleSuffix`.
- **`RouteTitle`**: the same title and description for a page that lays out its own header row
  (actions beside it). `description=""` leaves the description out (use it for a page under an
  entry whose description would not fit, like Export history under Translations).
- **`PageHeader`** directly when the text is the page's own (layouts with a nav-group record).

Don't hand-roll an `<h1>`. A chip that identifies the page (the data gateway's `/gateway`
endpoint) goes in `titleSuffix`, beside the title, not in a toolbar.

## Section headings

Inside a page (and at the top of list panels): a 13px bold uppercase title, the description
inline after it in `text-[13px] text-muted-foreground`, and a count chip:

```tsx
<span className="rounded-[5px] bg-primary/15 px-1.5 text-[10px] font-semibold leading-4 tabular-nums text-primary">
  {count}
</span>
```

The primary tint is deliberate: the older `bg-surface-warm` chip is invisible on glass.

## Tables

### A table with a search: the notification table's anatomy

Any table whose search and filters live with it uses `ConfigsTableShell`
(`components/configs-table-shell/configs-table-shell.tsx`), as `/secret-management/notification`,
IAM roles, permissions and signup links do:

- one glass card, the card's own 20px padding holds everything;
- the toolbar (search, Filters sheet, primary action) at the top, 20px above the table;
- the table's first and last cells drop their side padding so the text lines up under the
  search box;
- pagination in a footer below a divider, right-aligned; `footer` is optional.

Grid-row tables (Users) follow the same metrics by hand; outside selection mode the checkbox
column collapses so names line up under the search.

### Rows and headers

- **Rows are continuous** (`border-b border-border/50`, `hover:bg-primary/5`), never separate
  rounded cards with gaps. Row cards are only for short lists of large items.
- **Header row:** transparent, only a bottom border (no top border), 40px high, labels 11px
  uppercase primary. Grid-row headers carry `data-grid-header` so their sort buttons inherit the
  label style. Every `thead` on a frosted page gets this from `frost-pages.css`.
- **Sticky headers** (`thead.sticky`, grid headers with `sticky`) get a near-solid frosted fill
  (`--glass-solid` + blur) so rows don't show through the labels.
- **Row actions:** ghost icon buttons `h-8 w-8 rounded-sm`, `aria-label` set; never round.
- A card whose first child is a table drops its own padding so the header row sits flush.

## Lists, selection and filters

- **Selected item** (list panels, organization list, schema explorer, sidebar): a primary-tint
  fill, `bg-primary/10 text-primary`, `rounded-sm`. **No left-bar accent.** Mark it with
  `aria-current`.
- **List panels** (data access schemas, data gateway schemas): one header block (section heading
  with count, search field, filter pills) with no dividers inside it, one line above the rows.
- **Filter badges** (All / services, Entity / Child): rounded pills,
  `h-[25px] rounded-full border px-2.5 text-[11px]`, active `border-primary/30 bg-primary/10
  text-primary font-semibold`.
- **Separators:** one line between regions, not one per band. Before adding a border, check the
  neighbour doesn't already draw one.

## Fields and option cards

- **Fields are solid white** on glass and in modals (the card colour in dark): inputs, textareas,
  select triggers, search boxes. The field tokens (`--glass-field`, `--modal-field`) are solid;
  don't make a field translucent.
- **Composite search boxes** (icon + input in one bordered wrapper): the wrapper is the field
  (`rounded-sm border bg-background`, it gets the field fill) and the inner `input` is
  `bg-transparent`. Never `bg-card` on the wrapper: `.bg-card.border` is the glass-card selector.
- **Option cards** (a bordered card whose direct child is a radio, switch or checkbox:
  database source, Collection name editable, key source) are solid white wherever they sit; a
  checked radio card keeps a light primary tint. This is a rule in `globals.css`, so the markup
  just needs the control as a direct child of the bordered card.
- **Read-only field tiles** (a bordered box with a faint `bg-muted/…` fill, like "Enable date")
  are white too.
- **Drop zones** (`border-dashed`) inside glass or modals are white.

## Buttons

- One primary (filled) action per decision area.
- **Outline buttons** on glass and in modals are translucent glass with a hairline, filling white
  on hover; matched by the kit's outline signature (`border-input bg-background`), so hand-rolled
  outline links get it too.
- A small segmented switch (REST | GraphQL) is a field-style control
  (`rounded-sm border bg-[var(--glass-field)]`), not a `bg-card` box (that turns into a card).

## Tabs

Underline tabs everywhere, as in Blocks One: a hairline under the row, the active tab in primary
with a 2px underline sitting on it. Never segmented pills or tinted pill triggers. Panel tabs
(the playground's Params / Headers / Body, response Body / Headers) are underline tabs on their
row's divider. Below `md`, a tab list may become a `Select`.

## Menus, tooltips, dialogs, sheets

- **Dropdowns, selects, popovers, hover cards** use `frost-pop` (in the kit). A command list
  inside one is see-through.
- **Tooltips** (`components/ui-kits/tooltip/tooltip.tsx`) render through a portal (so no card or
  scroll container crops them) and carry their own provider (a `Tooltip` works without a
  `TooltipProvider`). Tests that need tooltip text without hovering mock this module, not
  genesis-os.
- **Dialogs** (`modal-glass`) blur and dim the page; cards inside a dialog become light tiles.
- **Side sheets** dim the page but do **not** blur it (filter sheets keep the list readable).

## Loading: skeletons, not spinners

Loading **content** shows a skeleton in the content's shape:

- `ContentSkeleton` (`components/content-skeleton/content-skeleton.tsx`), variants `list`,
  `form`, `detail`, `code`, `chart`, `canvas`; pass `label` for the screen-reader text.
- `GlassListSkeleton` (`components/glass-list-skeleton/glass-list-skeleton.tsx`) for a page of
  tables (toolbar + table cards).
- Skeletons use the kit `Skeleton` (`data-skeleton`), which takes the breathing glass tint on
  frosted pages.

A **spinner** stays only for an **action in progress** where nothing is about to appear in place:
a button's own spinner, a request being sent, a restore or translation running, a live wait for
events, a download being prepared.

## Empty states

`EmptyState` (`components/ui-kits/empty-state`) is glass on its own and see-through inside a
card, table or modal; its icon tile is a primary tint. Inside a table it sits in a full-width
cell; don't give it its own border or shadow.

## Sidebar

- Selected item: primary tint, as above.
- **Language switcher**: `SidebarLanguageSelector`
  (`components/layout/app-sidebar/sidebar-language-selector.tsx`), Blocks One's sidebar variant:
  a framed row (language icon, current language's name, chevron) opening upward into a radio list
  with each language's code. The languages come from genesis-os for the project.

## Command palette

⌘K is one palette per shell (console, project, dashboard), all on the engine copy in
`pages/console/palette/`. Its rules (naming, grouping, the arrow rule, pick and inline-form
flows) are in the engine guide, `COMMAND_PALETTE.md` in `@seliseblocks/genesis-os`; what is specific to Blocks OS (the three wrappers,
`SHARED_COMMANDS` / `PROJECT_COMMANDS`, flows, translated text) is in
`components/layout/command-palette/AGENTS.md`. Palette rows keep the palette's own styles
(`flow-shell.tsx`, `palette-styles.tsx`); don't restyle them per command.

## Scrollbars

One thin scrollbar everywhere, the `ScrollArea` look: a 4px rounded thumb in the border colour,
no track. It is the `::-webkit-scrollbar` rules in `globals.css`. Don't set `scrollbar-width` on
an element except for Firefox (inside `@supports not selector(::-webkit-scrollbar)`): Chromium
ignores the custom scrollbar wherever `scrollbar-width` is set. `[scrollbar-width:none]` to hide
a scrollbar is fine.

## Checklist for a new page

1. Render inside a frame (or add the page to one); no bare `<main className="p-6">`.
2. Name it with `RoutePageHeader` / `RouteTitle` (add a sidebar `desc` if the entry has none).
3. Tables with a search: `ConfigsTableShell`; continuous rows; header labels from the scope.
4. Fields white, option cards white, outline buttons from the kit; no hand-rolled `bg-card`
   wrappers around inputs.
5. Underline tabs; pill filters; primary-tint selection, no left bars.
6. Loading content with `ContentSkeleton` / `GlassListSkeleton`; spinners only for actions.
7. Check light and dark, phone width (no horizontal page scroll), keyboard focus rings.
