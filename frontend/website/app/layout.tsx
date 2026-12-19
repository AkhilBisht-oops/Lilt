import "./globals.css";
import { brand, links, Page } from "./content";
import type { Metadata } from "next";
export const metadata: Metadata = {
  title: {
    default: brand.name + " — Offline voice typing for Windows",
    template: "%s · " + brand.name,
  },
  description:
    "Explore a Windows dictation interface with offline setup, language preferences and a personal dictionary. Try the interactive sample.",
};
function Logo() {
  return (
    <a className="logo" href="/" aria-label={brand.name + " home"}>
      <svg
        width="36"
        height="36"
        viewBox="0 0 36 36"
        fill="none"
        aria-hidden="true"
      >
        <g stroke="currentColor" strokeWidth="4.5" strokeLinecap="round">
          <path d="M4 16v5m7-12v18m7-23v28m7-21v14m7-10v6" />
        </g>
      </svg>
      {brand.name}
    </a>
  );
}
const nav: Page[] = ["features", "pricing", "docs", "faq"];
function Items() {
  return nav.map((key) => (
    <a key={key} href={"/" + key + "/"}>
      {links[key]}
    </a>
  ));
}
export default function Layout({ children }: { children: React.ReactNode }) {
  return (
    <html lang="en">
      <body>
        <a className="skip" href="#main">
          Skip to content
        </a>
        <header className="wrap flex items-center justify-between">
          <Logo />
          <nav className="mainnav flex items-center gap-9" aria-label="Site">
            <Items />
          </nav>
          <a className="btn small" href="/download/">
            Windows beta <span aria-hidden="true">↗</span>
          </a>
          <details className="menu">
            <summary>Menu</summary>
            <nav aria-label="Mobile">
              <Items />
            </nav>
          </details>
        </header>
        <main id="main">{children}</main>
        <footer>
          <div className="wrap">
            <div className="flex flex-wrap justify-between items-center gap-6">
              <Logo />
              <nav
                aria-label="Footer"
                className="flex gap-x-6 gap-y-3 flex-wrap"
              >
                {(Object.keys(links) as Page[]).map((k) => (
                  <a key={k} href={"/" + k + "/"}>
                    {links[k]}
                  </a>
                ))}
              </nav>
            </div>
            <p>Windows interface preview · No public release yet</p>
          </div>
        </footer>
      </body>
    </html>
  );
}
