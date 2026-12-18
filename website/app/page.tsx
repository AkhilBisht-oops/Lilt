import { Demo } from "./Demo";
import { brand } from "./content";
import { Features, Plans, Questions } from "./Parts";
export default function Home() {
  return (
    <>
      <div className="wrap hero">
        <section>
          <span className="eyeline">
            <span className="dot" />
            Windows 11 · Design preview
          </span>
          <h1>
            Say it.
            <br />
            <em>See it typed.</em>
          </h1>
          <p className="lead">
            {brand.name} is an offline voice typing project for Windows. Try a
            spoken correction in English, Hindi or Hinglish and see how the
            words change.
          </p>
          <div className="flex flex-wrap items-center gap-x-7 gap-y-4">
            <a className="btn" href="/download/">
              <svg
                width="17"
                height="17"
                fill="currentColor"
                viewBox="0 0 17 17"
                aria-hidden="true"
              >
                <path d="M0 0h8v8H0zm9 0h8v8H9zM0 9h8v8H0zm9 0h8v8H9z" />
              </svg>
              Check beta availability
            </a>
            <a className="line" href="#how">
              How it works ↓
            </a>
          </div>
        </section>
        <Demo />
      </div>
      <section className="wrap block" id="how">
        <span className="kicker">Inside the preview</span>
        <h2>One shortcut, from thought to text.</h2>
        <Features />
      </section>
      <section className="product">
        <div className="wrap block">
          <span className="kicker">Desktop interface</span>
          <h2>A quiet place for your voice.</h2>
          <p className="sub">
            The Windows preview uses sample data. Real audio and typing still
            need verification.
          </p>
          <img
            className="shot"
            src="/desktop.png"
            width="1120"
            height="730"
            loading="lazy"
            alt="Desktop preview showing the dictation control, microphone choice and language settings"
          />
        </div>
      </section>
      <section className="wrap block">
        <h2>Plans in development</h2>
        <Plans />
      </section>
      <section className="wrap block duo">
        <h2>Good to know</h2>
        <Questions />
      </section>
    </>
  );
}
