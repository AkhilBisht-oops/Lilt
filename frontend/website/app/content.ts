import brand from "../../docs/design/brand.json";
export { brand };
export const links = {
  features: "Features",
  download: "Download",
  pricing: "Pricing",
  docs: "Guide",
  faq: "FAQ",
  privacy: "Privacy",
  terms: "Terms",
  contact: "Support",
  releases: "Release notes",
} as const;
export type Page = keyof typeof links;
export const plans = [
  { name: "Free", amount: 0, text: "Try basic dictation." },
  { name: "Plus", amount: 149, text: "Personal spelling and text formatting." },
  {
    name: "Pro",
    amount: 299,
    text: "Local rewriting and help with selected text.",
  },
  {
    name: "Agent",
    amount: 599,
    text: "Reusable routines with approval controls.",
  },
];
// Supply only after a signed artifact, hash and publication approval exist.
export const release:
  | { filename: string; version: string; sha256: string }
  | undefined = undefined;
export const supportEmail: string = "";
export const faq = [
  [
    "Can I download it today?",
    "The desktop interface is in preview. Check the download page for verified Windows builds. There is no installer for public use yet.",
  ],
  [
    "Does this demo use my microphone?",
    "No. The browser plays a scripted example. It never requests microphone access, records audio or transcribes your speech.",
  ],
  [
    "What will I need for offline use?",
    "The planned desktop setup needs Windows 11 x64, a microphone and a compatible speech model. You can choose a model download or import a local model file in the setup preview.",
  ],
  [
    "Which languages can I try here?",
    "The demo includes English, Hindi and Hinglish examples. Real recognition quality still needs testing across speakers and microphones.",
  ],
  [
    "Will I need an account?",
    "The desktop setup is designed for local use without signing in. No accounts or payments are available here.",
  ],
  [
    "Can I keep a copy of my words?",
    "History starts off in the interface. The preview lets you turn it on, inspect sample entries, export a copy or clear the list. Exported files remain on your device until you remove them.",
  ],
];
export const features = [
  [
    "01",
    "Speak in your own words",
    "Try a sample in English, Hindi or Hinglish. See how a correction changes the sentence before you would insert it.",
  ],
  [
    "02",
    "Keep your spelling",
    "Use a personal dictionary for names and a spoken shortcut for a phrase you type often.",
  ],
  [
    "03",
    "Choose what stays",
    "The desktop design keeps history off by default. Choose a microphone and a model on your computer, then review your privacy settings.",
  ],
];
