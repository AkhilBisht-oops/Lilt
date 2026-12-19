# Voice typing interface

## Identity

The five-bar mark represents a short spoken phrase. An orange line drawing follows the same shape in the desktop banner and the website example. The line drawing is decorative. Only the small floating meter uses the current session level.

Change the provisional name and platform in [brand.json](brand.json). The desktop project embeds that file, the website imports it and the packaging script reads it. Rebuild both projects and replace any screenshots after a rename. The preview filename is separate from the production name. Keep the installer AppId stable across updates once approved.

## Visual tokens

| Role | Light | Dark | Use |
| --- | --- | --- | --- |
| Paper | #FAFAF6 | #14211F | Window |
| Rail | #F1F3ED | #0F1B1A | Navigation |
| Sheet | #FFFFFF | #1C2C29 | Cards and inputs |
| Ink | #163934 | #EBF5F1 | Body text |
| Muted | #516761 | #AFC4BD | Secondary text |
| Line | #DCE4DC | #354A45 | Separators |
| Tint | #D7EAE1 | #27453B | Selection |
| Strong | #124D41 | #A6E6CB | Primary control |
| Inverse | #FFFFFF | #132F28 | Primary control label |
| Accent | #D8552E | #FF946F | Indicator and focus accent |

Desktop brushes live in `Palette.Apply`. Reuse `Styles/System.xaml` for control treatments. Keep a single primary action per panel, with secondary actions beside it. Defaults use a 192 DIP navigation column, 30 DIP inset, 12 DIP panel separation, 14 DIP panel corners and 9 DIP button corners. Use a 26 DIP heading, 16 DIP labels, 14 DIP body and 13 DIP secondary text. Navigation icons use 16 DIP. Avoid decorative shadows on desktop.

The web uses the CSS variables in `website/app/globals.css`. The warm background and dark teal emphasis match the app. Georgia is reserved for prominent headings. Body text uses system fonts. The website adds a soft shadow under the message card. Its responsive rules change at 1050, 820 and 430 CSS pixels. The menu collapses into a native disclosure. Prices and availability are data in `app/content.ts`.

## Interaction and accessibility

- Display the actual phase in words. Keep transcripts away from the floating overlay. Publish safe notices with an action the user can take.
- The overlay uses a fixed dark surface. It follows the foreground monitor's work area and clamps its origin. Statuses such as completion and errors time out after 2.7 seconds. Review stays open until resolved. The main window provides keyboard-accessible alternatives.
- Wave ticks run every 65 ms while visible and active. A quieter setting suppresses synthetic movement. The web demo takes 1.65 seconds and allows an early result. Respect the OS preference for reduced motion and the desktop preference. Meaning never depends on animation.
- Keep labels, focus indicators, descriptive button text, automation names, native control semantics, the website skip link and language tags. Use the keyboard alone to reach settings, expand original text, recover from errors and cancel a session. Test Narrator, Windows high contrast and real mixed-DPI displays before release.
- Native Segoe UI, Georgia and Segoe MDL2 Assets are referenced from the operating system. No font files are redistributed. Vector paths and sample wording were created for this project. The sample dashboard image is rendered from the WPF preview.

## UI review

The dashboard uses synthetic data, including all counts. The history list starts hidden. A user can enable it under Settings → Privacy and apply changes. The mock intentionally resets on process exit. Keep the preview marker in screenshots. The production host must supply approved labels, statistics and capabilities. Do not present simulated recognition quality or plan entitlements as measured performance.
