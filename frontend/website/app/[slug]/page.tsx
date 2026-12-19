import { brand, links, Page, release, supportEmail } from "../content";
import { Features, Plans, Questions } from "../Parts";
import { Demo } from "../Demo";
export const dynamicParams = false;
export function generateStaticParams() {
  return Object.keys(links).map((slug) => ({ slug }));
}
type Params = { params: Promise<{ slug: Page }> };
export async function generateMetadata({ params }: Params) {
  return { title: links[(await params).slug] };
}
function Download() {
  if (
    release &&
    /^[\w.-]+\.exe$/i.test(release.filename) &&
    /^[a-f0-9]{64}$/i.test(release.sha256)
  )
    return (
      <>
        <a className="btn" download href={"/" + release.filename}>
          Download {release.version}
        </a>
        <p>
          SHA-256 <code>{release.sha256}</code>
        </p>
      </>
    );
  return (
    <>
      <h2>Windows beta in preparation</h2>
      <p>
        The installer is unavailable while the speech engine, signing and
        installation tests are pending. The desktop preview contains sample data
        only.
      </p>
      <h3>Planned requirements</h3>
      <p>
        {brand.platform}, a working microphone and local storage for the speech
        model. Final requirements will accompany the tested release.
      </p>
      <a className="btn" href="/#demo">
        Explore the example
      </a>
    </>
  );
}
const titles: Record<Page, string> = {
  features: "From speech to a message",
  pricing: "Planned pricing",
  download: "Download",
  docs: "Guide to the preview",
  faq: "Common questions",
  privacy: "Preview privacy",
  terms: "Preview terms",
  contact: "Support",
  releases: "Release notes",
};
function Body({ slug }: { slug: Page }) {
  switch (slug) {
    case "features":
      return (
        <>
          <Features />
          <Demo />
        </>
      );
    case "pricing":
      return <Plans />;
    case "download":
      return <Download />;
    case "faq":
      return <Questions />;
    case "docs":
      return (
        <>
          <h2>Explore without a microphone</h2>
          <ol>
            <li>
              Open the <a href="/#demo">message demo</a> and choose a language.
            </li>
            <li>Read the spoken version. Play the demo to see a correction.</li>
            <li>Reset the message or switch languages to try again.</li>
          </ol>
          <h2>Desktop preview for testers</h2>
          <p>
            Open Setup to choose a language, input device, local model and
            shortcut. The microphone test runs a simulation. Try History with
            storage enabled, then turn it off to hide sample entries. Changes in
            the test app last for the current session.
          </p>
          <a href="/faq/">Read the FAQ →</a>
        </>
      );
    case "privacy":
      return (
        <>
          <p>
            This site displays prepared text and a desktop screenshot. The
            sample runs in your browser without contacting a speech service. The
            page does not request microphone access, create accounts, collect
            payment details or use analytics.
          </p>
          <p>
            In the separate Windows UI preview, sample data and edits live in
            memory. Explicit exports create local files. Keep real personal
            information out of this preview.
          </p>
          <p>
            Hosting logs, retention and any production diagnostics must be
            documented before public release.
          </p>
        </>
      );
    case "terms":
      return (
        <>
          <p>
            This is a pre-release design preview for evaluation. Examples
            illustrate an intended experience. Accuracy, language coverage and
            compatibility have not been certified.
          </p>
          <p>
            Prices are proposals and create no purchase or subscription.
            Distribution terms and the final privacy policy are pending release
            review.
          </p>
        </>
      );
    case "contact":
      return (
        <>
          <h2>Report a preview issue</h2>
          <p>
            Include your Windows version, the page you tried, steps to reproduce
            the problem and the expected result. Remove personal text, account
            details and recordings.
          </p>
          {supportEmail ? (
            <a href={"mailto:" + supportEmail}>Email support</a>
          ) : (
            <p>
              For this private review, reply to the person who shared the
              preview. Public support is not open yet.
            </p>
          )}
          <a href="/docs/">Open the preview guide →</a>
        </>
      );
    case "releases":
      return (
        <>
          <h2>Interface preview · 19 December 2026</h2>
          <p>
            Includes sample dictation in three languages, a desktop walkthrough
            and model and privacy controls. This is a design milestone. A
            verified installable build is still pending.
          </p>
          <a href="/download/">Check Windows availability →</a>
        </>
      );
  }
}
export default async function PageView({ params }: Params) {
  const { slug } = await params;
  return (
    <article className="wrap detail">
      <span className="kicker">{brand.name} for Windows</span>
      <h1>{titles[slug]}</h1>
      <Body slug={slug} />
    </article>
  );
}
