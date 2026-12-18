"use client";
import { useEffect, useState } from "react";
const samples = [
  [
    "English",
    "Hey Mira, um, I’ll meet you at five, actually six, outside the library.",
    "Hey Mira, I’ll meet you at 6 outside the library.",
    "en",
  ],
  [
    "हिन्दी",
    "मीरा मैं तुमसे पाँच बजे नहीं छह बजे लाइब्रेरी के बाहर मिलूँगा",
    "मीरा, मैं तुमसे छह बजे लाइब्रेरी के बाहर मिलूँगा।",
    "hi",
  ],
  [
    "Hinglish",
    "Mira kal five baje actually six baje library ke bahar milte hain",
    "Mira, kal 6 baje library ke bahar milte hain.",
    "hi-Latn",
  ],
];
export function Ribbon() {
  return (
    <svg
      className="ribbon"
      viewBox="0 0 720 540"
      aria-hidden="true"
      preserveAspectRatio="none"
    >
      {Array.from({ length: 46 }, (_, i) => (
        <path
          key={i}
          d={`M -5 ${250 + i * 2.5} C 145 ${560 - i * 5}, 202 ${-15 + i * 7}, 332 ${165 + i * 5} S 551 ${660 - i * 8}, 735 ${85 + i * 5.7}`}
          stroke="currentColor"
          strokeWidth="1.4"
          fill="none"
        />
      ))}
    </svg>
  );
}
export function Demo() {
  const [lang, setLang] = useState(0),
    [state, set] = useState<"raw" | "play" | "clean">("raw");
  const [label, raw, clean, code] = samples[lang];
  useEffect(() => {
    if (state === "play") {
      const id = setTimeout(() => set("clean"), 1650);
      return () => clearTimeout(id);
    }
  }, [state]);
  return (
    <div id="demo" className="scene">
      <Ribbon />
      <section className="paper" aria-label="Dictation example">
        <div className="flex items-center justify-between">
          <div className="flex gap-1.5" aria-hidden="true">
            <i />
            <i />
            <i />
          </div>
          <span className="caption">Example message</span>
          <span aria-hidden="true">↗</span>
        </div>
        <div className="switcher" role="group" aria-label="Example language">
          {samples.map(([name], i) => (
            <button
              key={name}
              onClick={() => {
                setLang(i);
                set("raw");
              }}
              aria-pressed={i === lang}
            >
              {name}
            </button>
          ))}
        </div>
        <p className="message" lang={code} aria-live="polite">
          {state === "clean" ? clean : raw}
          <b aria-hidden="true" />
        </p>
        <span className="caption">
          {state === "clean" ? "Formatted text" : "Spoken version"} · {label}
        </span>
        <button
          className="player"
          data-play={state === "play"}
          onClick={() =>
            set(state === "raw" ? "play" : state === "play" ? "clean" : "raw")
          }
        >
          <span className="playIcon" aria-hidden="true">
            {state === "raw" ? "▶" : state === "play" ? "■" : "↺"}
          </span>
          <span className="wave" aria-hidden="true">
            {[
              8, 12, 9, 21, 32, 19, 9, 15, 26, 29, 17, 9, 11, 18, 31, 18, 10, 6,
            ].map((h, i) => (
              <i
                key={i}
                style={{ height: h, animationDelay: -i * 0.12 + "s" }}
              />
            ))}
          </span>
          {state === "raw"
            ? "Play demo"
            : state === "play"
              ? "Show result"
              : "Reset demo"}
        </button>
      </section>
      <div className="sceneNote">Simulated example · Microphone off</div>
    </div>
  );
}
