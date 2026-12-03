---
name: Omarchy Notes Stack Efficiency Report
description: A calm comparative test annual for reading measured results and inspecting their scope.
colors:
  page: "#f5f7f6"
  surface: "#ffffff"
  surface-soft: "#eaf0ed"
  surface-hover: "#e1e9e5"
  ink: "#182823"
  muted: "#54665d"
  faint: "#687a70"
  line: "#cbd7d0"
  line-strong: "#a5b7ab"
  accent: "#245e46"
  accent-hover: "#174731"
  accent-soft: "#e2eee6"
  on-accent: "#ffffff"
  rust: "#ae482a"
  csharp: "#3256ba"
  track: "#e3e9e5"
  selection: "#c4decc"
  focus: "#27744f"
  page-dark: "#121c18"
  surface-dark: "#19261f"
  surface-soft-dark: "#213229"
  surface-hover-dark: "#2a3c31"
  ink-dark: "#edf2ee"
  muted-dark: "#b0c1b5"
  faint-dark: "#a3b5a8"
  line-dark: "#394b3f"
  line-strong-dark: "#5c7261"
  accent-dark: "#a0d9b7"
  accent-hover-dark: "#c4ead2"
  accent-soft-dark: "#223d2d"
  on-accent-dark: "#152a1c"
  rust-dark: "#f0ac88"
  csharp-dark: "#a7baff"
  track-dark: "#293a2e"
  selection-dark: "#375e42"
  focus-dark: "#b8e8c8"
typography:
  display:
    fontFamily: "Noto Sans, sans-serif"
    fontSize: "clamp(3.35rem, 5.6vw, 4.7rem)"
    fontWeight: 500
    lineHeight: 1.06
    letterSpacing: "-0.04em"
  headline:
    fontFamily: "Noto Sans, sans-serif"
    fontSize: "clamp(2rem, 3.3vw, 2.75rem)"
    fontWeight: 500
    lineHeight: 1.15
    letterSpacing: "-0.035em"
  title:
    fontFamily: "Noto Sans, sans-serif"
    fontSize: "1.25rem"
    fontWeight: 500
    lineHeight: 1.35
    letterSpacing: "-0.02em"
  body:
    fontFamily: "Noto Sans, sans-serif"
    fontSize: "17px"
    fontWeight: 400
    lineHeight: 1.65
  label:
    fontFamily: "Noto Sans, sans-serif"
    fontSize: "0.79rem"
    fontWeight: 500
  data:
    fontFamily: "Noto Sans, sans-serif"
    fontSize: "0.77rem"
    fontWeight: 400
    lineHeight: 1.5
  code:
    fontFamily: "ui-monospace, Cascadia Code, monospace"
    fontSize: "0.82em"
rounded:
  bar: "2px"
  control: "6px"
  segmented: "8px"
  panel: "12px"
spacing:
  field-gap: "7px"
  compact-gap: "8px"
  control-gap: "12px"
  chart-gap: "18px"
  group-gap: "24px"
  gutter-mobile: "20px"
  gutter-tablet: "32px"
  gutter: "48px"
  column-gap: "64px"
components:
  button-theme:
    backgroundColor: "transparent"
    textColor: "{colors.ink}"
    rounded: "{rounded.control}"
    padding: "9px 12px"
  button-secondary:
    backgroundColor: "transparent"
    textColor: "{colors.accent}"
    rounded: "{rounded.control}"
    padding: "10px 20px"
  button-segment:
    backgroundColor: "transparent"
    textColor: "{colors.muted}"
    rounded: "{rounded.control}"
    padding: "8px 16px"
  button-segment-selected:
    backgroundColor: "{colors.accent}"
    textColor: "{colors.on-accent}"
    rounded: "{rounded.control}"
    padding: "8px 16px"
  input-select:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.ink}"
    rounded: "{rounded.control}"
    padding: "10px 32px 10px 12px"
  input-number:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.ink}"
    rounded: "{rounded.control}"
    padding: "10px 12px"
  input-search:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.muted}"
    rounded: "{rounded.control}"
    padding: "0 12px"
  navigation-link:
    textColor: "{colors.muted}"
    rounded: "{rounded.control}"
    padding: "10px 12px"
  navigation-link-current:
    backgroundColor: "{colors.accent-soft}"
    textColor: "{colors.accent}"
    rounded: "{rounded.control}"
    padding: "10px 12px"
  comparison-panel:
    backgroundColor: "{colors.surface}"
    rounded: "{rounded.panel}"
    padding: "27px 30px 25px"
  workday-panel:
    backgroundColor: "{colors.accent-soft}"
    rounded: "{rounded.panel}"
    padding: "32px"
  table-head:
    backgroundColor: "{colors.surface-soft}"
    textColor: "{colors.muted}"
    typography: "{typography.data}"
    padding: "14px"
  disclosure-summary:
    textColor: "{colors.ink}"
    padding: "17px 0"
---

# Design System: Omarchy Notes Stack Efficiency Report

## Overview

**Creative North Star: "Comparative Test Annual"**

This system belongs to the single HTML efficiency report and its generator. It does not define the Rust or Avalonia applications. The report uses quiet technical typography, green neutral grounds and paired measurement strips to make a long study comfortable to read and straightforward to inspect.

The page gives results room without making ordinary prose theatrical. Exact figures, nearby qualifications and reader-controlled depth carry the visual interest. Light and dark themes preserve the same hierarchy and series identities; material stays flat and digital.

**Key Characteristics:**

- Restrained prose, generous chapter spacing and compact evidence tables.
- Two stable series colors on shared chart scales.
- Border-led structure, visible keyboard states and persistent reading position.

## Colors

The palette combines slightly green light neutrals and deep forest dark neutrals with rust and cobalt measurement colors. Frontmatter contains the normative values; each `-dark` token replaces its unsuffixed counterpart through the same CSS custom property under `html[data-theme="dark"]`.

### Primary

- **Forest control accent** (`accent`, `accent-hover`, `accent-soft`, `on-accent`): links, selected controls, the current chapter and the calculator result. Soft tint groups the working-day model without implying which stack wins.
- **Keyboard green** (`focus`): the visible focus outline. `selection` provides a separate readable text-selection ground.

### Secondary

- **Rust orange** (`rust`): Rust series labels, bars and figures.
- **Cobalt blue** (`csharp`): C# series labels, bars and figures.

**The Series Identity Rule.** Rust remains orange and C# remains blue when a metric, profile or theme changes. The control accent never encodes the winner.

### Neutral

- **Reading ground** (`page`): body and sticky masthead.
- **Panel ground** (`surface`): comparison panels, form fields and the mobile contents menu.
- **Soft ground** (`surface-soft`, `surface-hover`): table headers, notes and hover feedback.
- **Reading ink** (`ink`, `muted`, `faint`): primary prose, supporting context and quiet anchor controls.
- **Rules** (`line`, `line-strong`): chapter boundaries and stronger table or field edges. `track` keeps both chart series on a visible common ground.

The theme follows the operating-system preference until the reader chooses one, then stores that choice. Print uses the report's dedicated light palette.

## Typography

**Display and Body Font:** Noto Sans, with sans-serif fallback. Regular and medium faces are embedded in the report for offline reading.

**Code Font:** the platform monospace stack, led by `ui-monospace` and Cascadia Code.

**Character:** A single humanist sans-serif carries prose, navigation and measurements. Medium weight supplies emphasis; the implementation disables synthesized faces. Tabular numerals keep charts, tables and model totals aligned.

### Hierarchy

- **Display:** the frontmatter display role, limited to a short headline (18ch). At tablet width it uses a more viewport-sensitive clamp; at phone width it becomes (3rem), line height (1.08), with a narrower measure (15ch).
- **Headline:** the headline role separates chapters; phone headings become (2.05rem).
- **Title:** the title role introduces subsections. Chart titles step down to fit compact comparisons.
- **Body:** the body role uses a reading measure (70ch). The introduction is larger (1.27rem), line height (1.6), and shorter (52ch); on phones it becomes (1.12rem). The root body size becomes (16px) on phones.
- **Label and data:** compact field labels and table text use the frontmatter roles. Supporting notes stay at least (0.75rem); strong text uses medium weight (500).
- **Result figures:** the working-day result uses a fluid size (2.4–3.8rem), medium weight and tight tracking, with its unit attached on the same baseline when space permits.

## Layout

The centered report frame caps at (1344px), with a contents rail (180px), a flexible reading area and a column gap (64px). Outer gutters use the frontmatter desktop gutter. Prose stays narrower than charts and tables. Chapters use large vertical intervals (82px before, 88px after) and a thin top rule; the opening chapter starts sooner (64px).

At widths up to (1100px), gutters become (32px), the rail becomes (160px) and its gap becomes (36px). At (960px) and below, the rail yields to a contents disclosure in the masthead, and the reading frame caps at (800px). At (600px) and below, gutters become (20px), controls and comparison columns stack, and chapter intervals tighten (50px before, 56px after). Beyond (1550px), the rail gap expands to (80px).

The sticky masthead and scroll offsets keep chapter anchors visible. Its height steps from (76px) to (68px), then (64px). Ordinary header, navigation and action targets are at least (44px) tall; dense in-table scope links are smaller. Wide tables scroll within focusable named regions rather than widening the page. Phone tables retain a minimum data width (520px).

**The Shared Scale Rule.** A paired chart uses one maximum for both stacks. Labels, exact values, units and the scale description remain visible beside the bars; changing a comparison updates its context as well as its geometry.

Print removes sticky navigation and controls, opens evidence disclosures, expands operation rows and repeats table headers. It uses a single column and keeps figures and rows together where possible.

## Elevation & Depth

**The Flat Reading Plane Rule.** Chapters, charts, tables and the calculator stay flat. Neutral or accent tints, thin borders and spacing establish grouping; they do not acquire decorative shadows.

The one lifted surface is the mobile contents menu. Its soft shadow separates a temporary overlay from the report: light (`0 12px 32px rgb(19 40 28 / .12)`) and dark (`0 12px 32px rgb(0 0 0 / .28)`). This is structural elevation for an overlapping menu.

## Shapes

Controls and chapter links have gently rounded corners (`control`). Segmented groups have a slightly larger outer curve (`segmented`), and comparison panels, notes and the mobile menu use the panel radius (`panel`). Result bars stay nearly square (`bar`); small series marks repeat that geometry. Tables and chapter rules keep straight edges.

Icons are inline SVG with rounded stroke ends: (18px) square, stroke width (1.5). Report disclosures use the existing downward chevron and rotate it when open. Series names remain visible alongside their colored marks.

## Components

### Buttons and segmented controls

Quiet bordered theme and secondary actions use transparent grounds, medium compact text and the control radius. Hover strengthens the border and adds soft ground. The theme action includes an SVG and a label; phones retain the icon and accessible name. Disabled buttons reduce opacity and stop advertising a pointer action.

The segmented mode group uses a soft ground, a thin border and inset spacing (3px). Unselected choices use muted ink, hover uses the stronger soft ground, and the pressed choice uses the forest accent with its matching foreground. Selection is exposed through `aria-pressed`.

### Fields

Search, number and select fields use the panel ground, stronger rule, control radius and a minimum height (46px). Labels sit above with a small gap (`field-gap`). Hover and focus strengthen the border. Search wraps its icon and input in one frame and places the focus outline on that frame; number inputs use tabular figures. Native range controls inherit the forest accent.

### Navigation

Chapter links use muted text at rest, soft ground on hover, and accent text with accent tint for the current location. The rail updates `aria-current="location"` as the reader moves. Mobile contents uses the same links in an elevated disclosure; choosing a chapter or pressing Escape closes it. Escape returns focus to the contents trigger. A thin progress line tracks the reading position.

### Comparison panels and paired strips

Comparison panels are bordered, softly rounded containers with the frontmatter padding. Their headings share a baseline with compact context. Each paired strip has a text label, a common neutral track and a right-aligned exact value. Desktop tracks are (30px) tall; compact memory tracks are (20px). Phone strips reduce label and value columns while preserving both figures.

### Working-day model

The calculator uses a single accent-tinted panel with form and result columns. Two-column number fields lead to the blocking range; result figures and paired totals remain adjacent to the assumptions. On phones the result moves below the form behind a thin divider. The result is a modeled waiting estimate, and its qualification stays visible with it.

### Tables and disclosures

Tables use soft header ground, stronger outer horizontal rules and thin row dividers. Rows gain a soft hover ground. Numeric figures use tabular numerals; measured values retain units and sample context. Operation search supports the `/` shortcut, group filtering and a visible empty result state; expansion reveals more rows without leaving the chapter.

Evidence disclosures are plain horizontal ruled rows with generous triggers (64px minimum), medium text and an accent SVG chevron. Open state rotates the chevron (180 degrees), and expanded content remains in the reading flow. In-table scope disclosures use underlined text to fit the data density.

All interactive examples use a visible focus outline (2px), normally offset (5px); the search frame uses (3px). Optional motion is limited to control-color feedback (150ms ease-out) and changing bar width (450ms with the recorded easing). Reduced-motion preference removes those transitions and smooth scrolling.

## Do's and Don'ts

### Do:

- **Do** keep series labels, units, sample context and qualifications close to the figures they describe.
- **Do** reuse the complete theme pair for controls, tables, charts and page surfaces.
- **Do** keep long prose within the reading measure and let wider evidence use the full content column.
- **Do** preserve visible focus, semantic disclosure state and current-chapter state.

### Don't:

- **Don't** recolor the faster stack or use the control accent as a winner badge.
- **Don't** add shadows to ordinary report panels; reserve the recorded shadow for the overlapping contents menu.
- **Don't** request synthetic bold or add unembedded display fonts to this offline report.
- **Don't** let wide evidence tables force the whole page to scroll sideways.
