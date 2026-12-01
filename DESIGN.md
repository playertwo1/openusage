---
name: OpenUsage for Windows
description: An opaque AMOLED tray dashboard with paired 5h and weekly usage views and a configurable floating widget.
colors:
  background: "#000000"
  surface: "#000000"
  raised: "#141414"
  foreground: "#F4F4F6"
  muted: "#A9ABB5"
  border: "#242424"
  track: "#242424"
  accent: "#9A78FF"
  on-accent: "#1B0A26"
  accent-soft: "#3A2A4D"
  s5h: "#9A78FF"
  swk: "#36D98B"
  warning: "#FF985A"
  danger: "#FF453A"
  success: "#30D158"
  light-background: "#FCFCFD"
  light-surface: "#F2F2F5"
  light-raised: "#FFFFFF"
  light-foreground: "#202127"
  light-muted: "#64656D"
  light-border: "#E0E1E6"
  light-track: "#DDE0E5"
  light-accent: "#9B30D0"
  light-on-accent: "#FFFFFF"
  light-accent-soft: "#F3E8FB"
  light-s5h: "#9B30D0"
  light-swk: "#087F48"
  light-warning: "#A96500"
  light-danger: "#C73A33"
  light-success: "#22824B"
  mini-surface: "#000000"
typography:
  heading:
    fontFamily: "Segoe UI Variable, Segoe UI"
    fontSize: "20px"
    fontWeight: 600
  title:
    fontFamily: "Segoe UI Variable, Segoe UI"
    fontSize: "15px"
    fontWeight: 600
  body:
    fontFamily: "Segoe UI Variable, Segoe UI"
    fontSize: "13px"
    fontWeight: 400
  metric:
    fontFamily: "Segoe UI Variable, Segoe UI"
    fontSize: "12px"
    fontWeight: 600
  caption:
    fontFamily: "Segoe UI Variable, Segoe UI"
    fontSize: "11px"
    fontWeight: 400
  mini-label:
    fontFamily: "Segoe UI Variable, Segoe UI"
    fontSize: "9px"
    fontWeight: 600
rounded:
  widget: "14px"
  list: "10px"
  control: "8px"
  badge: "4px"
  meter: "2px"
  mini-ball: "16px"
spacing:
  xs: "4px"
  sm: "8px"
  md: "12px"
  lg: "16px"
  xl: "20px"
  page-gutter: "16px"
components:
  account-list:
    backgroundColor: "{colors.surface}"
    rounded: "{rounded.list}"
  account-head:
    height: "52px"
    padding: "12px"
  mini-widget:
    backgroundColor: "{colors.mini-surface}"
    rounded: "{rounded.widget}"
    padding: "8px 5px"
  mini-ball:
    backgroundColor: "{colors.mini-surface}"
    rounded: "{rounded.mini-ball}"
    size: "32px"
  meter-track:
    backgroundColor: "{colors.track}"
    rounded: "{rounded.meter}"
    height: "4px"
  meter-5h:
    backgroundColor: "{colors.s5h}"
    rounded: "{rounded.meter}"
    height: "4px"
  meter-week:
    backgroundColor: "{colors.swk}"
    rounded: "{rounded.meter}"
    height: "4px"
  button-primary:
    backgroundColor: "{colors.accent}"
    textColor: "{colors.on-accent}"
    rounded: "{rounded.control}"
    padding: "7px 11px"
    height: "32px"
  button-quiet:
    backgroundColor: "transparent"
    textColor: "{colors.foreground}"
    rounded: "{rounded.control}"
    padding: "7px 11px"
    height: "32px"
  segment-group:
    backgroundColor: "{colors.track}"
    rounded: "9px"
    padding: "3px"
  input:
    backgroundColor: "{colors.raised}"
    textColor: "{colors.foreground}"
    rounded: "{rounded.control}"
    padding: "9px 10px"
---

# Design System: OpenUsage for Windows

## Overview

**Creative North Star: "The AMOLED Gauge"**

The tray dashboard is a compact, black 600-logical-pixel panel organized around provider-reported limits. A restrained purple identifies the 5h window and an emerald green identifies Week; paired values, reset times, and a pace chart make the readings scannable without introducing estimated spend. The original OpenUsage and provider marks remain the product's identity.

The floating mini widget carries the same two-window language in an expanded panel or a ball-only mode. Both modes stay opaque, draggable, and positionable per monitor; hovering retains the usage flyout. Windows-native input, keyboard expansion, accessibility names, and saved provider/account order remain part of the visual behavior. Users may still choose light, dark, or system appearance and text size in Settings.

**Key Characteristics:**
- Pure black is the dark panel and widget material; charcoal marks raised controls and dividers.
- Purple means 5h; emerald means Week. Semantic warning colors are reserved for alerts.
- The provider owns all usage values, reset times, and chart data.
- Native keyboard and accessibility behavior is preserved alongside compact density.

## Colors

The approved dark surface is black with low-contrast charcoal structure, purple session data, emerald weekly data, and semantic alert hues; optional light mode remains supported by the implementation.

### Primary
- **Signal Purple** (`accent`, `s5h`): focused and selected controls plus the 5h usage window.

### Secondary
- **Week Emerald** (`swk`): the weekly usage window, bars, and chart series.

### Neutral
- **Black Canvas** (`background`, `surface`, `mini-surface`): opaque dashboard and mini-widget surfaces.
- **Charcoal Raised** (`raised`): lifted controls and selected surfaces.
- **Soft White Ink** (`foreground`): primary text on dark surfaces.
- **Muted Silver** (`muted`): supporting labels and secondary status.
- **Charcoal Divider** (`border`, `track`): subtle separators and unfilled meters.
- **Warm Warning**, **Alert Red**, **Confirm Green** (`warning`, `danger`, `success`): semantic status only.
- Light theme roles (`light-*`): preserve the implemented user-selectable light palette.

### Named Rules
**The Two Window Rule.** Purple identifies 5h and emerald identifies Week; keep these identities stable across rings, bars, labels, and chart marks.

**The Provider Truth Rule.** Show only provider-supplied values, reset times, and chart observations; never infer spend or usage.

## Typography

**Display and Body Font:** Segoe UI Variable (fallback Segoe UI)
**Label Font:** Segoe UI Variable (fallback Segoe UI)

**Character:** Compact, native Windows typography. A single family and restrained size steps keep provider names, values, and reset details legible in a narrow panel.

### Hierarchy
- **Heading** (600, 20px): prominent empty-state or page heading.
- **Title** (600, 15px): provider name and settings title.
- **Body** (400, 13px): standard content and controls.
- **Metric** (600, 12px): metric labels and key readings.
- **Caption** (400, 11px): secondary labels and status.
- **Mini label** (600, 9px): compact 5h and Week labels in the floating widget.

### Named Rules
**The Compact Readout Rule.** Keep supporting labels subordinate to values; scale text through the saved 100%, 110%, or 125% preference.

## Layout

The main window is 600 logical pixels wide, with a 520-pixel minimum, and grows vertically to its content while respecting the monitor work area. The shell groups compact Overview and Accounts navigation, refresh and settings actions, quick Remaining/Used and All/Favorites controls, a scrollable account area, and a footer with refresh status and Add Account. Account order follows saved order. Each account keeps its name above the two provider windows; values and reset details align at the right. The first account with a weekly window opens its pace chart by default.

The pace chart pairs observed weekly use with ideal pace and projection, 0/50/100% guides, and localized weekday labels. When the list and chart cannot fit in the monitor work area, the panel scrolls. Mini-widget placement and orientation are configurable per monitor; it snaps near work-area edges and its flyout remains within the available work area.

## Elevation & Depth

The dark system is flat and opaque: black surfaces, charcoal dividers, and a restrained raised charcoal role create separation. It does not require gradients, blur, transparency, or shadows. The Soft Transparency preference remains an implemented option outside the approved opaque presentation.

### Named Rules
**The Opaque Surface Rule.** Keep the approved AMOLED presentation solid black with tonal separation; avoid blur, gradients, and shadow-based depth.

## Shapes

The interface uses restrained rounded rectangles and thin dividers. Account list group corners are 10px; primary controls use 8px; plan badges use 4px; meters are 4px high with 2px corners. The expanded mini widget is a 14px pill, while Ball only is a 32px circle. Preserve original OpenUsage and provider marks.

## Components

### Account Readout
Keep identity and paired windows in one readable account group. The provider mark and account name lead; 5h and Week labels use stable violet and emerald tones; right-aligned values and reset times remain provider supplied. Include plan badges only when returned by the provider.

### Pace Chart
Show observed usage, ideal pace, projection, 0/50/100% guides, and localized weekday labels. The chart opens by default for the first account with a weekly window. Never add an estimated cost series.

### Mini Widget
The Expanded panel shows provider marks and names with labelled 5h and Week rows, percentages, and bars. Ball only presents the compact draggable circle. Both modes support monitor-aware placement and snapping; hover preserves the usage flyout.

### Settings Controls
Use native-feeling segmented controls, switches, and choice fields for appearance and usage presentation. Expose Expanded panel and Ball only modes alongside per-monitor placement settings. Keep keyboard expansion and accessibility names.

### Buttons and Focus
Quiet controls sit unobtrusively beside primary actions. Preserve visible keyboard focus, Windows input behavior, and named interactive controls.

## Do's and Don'ts

### Do:
- **Do** use pure black and subtle charcoal structure for the approved dark presentation.
- **Do** reserve violet for 5h and emerald for Week.
- **Do** preserve provider marks, saved account order, keyboard interaction, and accessibility names.
- **Do** keep values, reset times, charts, and alerts grounded in provider responses.
- **Do** cap the panel to the monitor work area and allow scrolling when content exceeds it.

### Don't:
- **Don't** invent usage, spend, reset times, or chart projections from non-provider data.
- **Don't** use transparency, blur, gradients, or shadows in the approved AMOLED surface.
- **Don't** repurpose violet or emerald as general severity colors; use semantic colors only for alerts.
