const path = require("node:path"),
  fs = require("node:fs"),
  assert = require("node:assert/strict"),
  http = require("node:http");
const base = path.resolve(__dirname, "../../website"),
  load = require("node:module").createRequire(path.join(base, "package.json"));
const { chromium } = load("playwright"),
  { AxeBuilder } = load("@axe-core/playwright");
const root = path.join(base, "out"),
  out = process.argv[2];
const server = http.createServer((req, res) => {
  const rel = decodeURIComponent(new URL(req.url, "http://localhost").pathname);
  const target = path.resolve(
    root,
    "." + rel + (rel.endsWith("/") ? "index.html" : ""),
  );
  if (
    !target.startsWith(root + path.sep) ||
    !fs.existsSync(target) ||
    !fs.statSync(target).isFile()
  ) {
    res.writeHead(404);
    res.end();
    return;
  }
  const mime = {
    ".html": "text/html; charset=utf-8",
    ".css": "text/css",
    ".js": "text/javascript",
    ".png": "image/png",
    ".svg": "image/svg+xml",
  };
  res.setHeader("Content-Type", mime[path.extname(target)] || "text/plain");
  fs.createReadStream(target).pipe(res);
});
server.listen(0, "127.0.0.1", async () => {
  let browser;
  try {
    browser = await chromium.launch();
    const url = "http://127.0.0.1:" + server.address().port,
      errors = [];
    for (const width of [1440, 390, 320]) {
      const context = await browser.newContext({
        viewport: { width, height: 900 },
        reducedMotion: "reduce",
      });
      const p = await context.newPage();
      p.on("pageerror", (e) => errors.push(String(e)));
      p.on("response", (r) => {
        if (r.status() >= 400) errors.push(r.status() + " " + r.url());
      });
      const pages = [
        "/",
        "/features/",
        "/download/",
        "/pricing/",
        "/docs/",
        "/faq/",
        "/privacy/",
        "/terms/",
        "/contact/",
        "/releases/",
      ];
      for (const slug of pages) {
        await p.goto(url + slug, { waitUntil: "networkidle" });
        assert.equal(await p.locator("h1").count(), 1);
        const bad = await p.evaluate(() =>
          Array.from(document.links)
            .filter(
              (a) =>
                a.pathname === location.pathname &&
                a.hash &&
                !document.getElementById(a.hash.slice(1)),
            )
            .map((a) => a.href),
        );
        assert.deepEqual(bad, []);
        const anchors = await p.evaluate(() =>
          Array.from(document.links)
            .filter((a) => a.hash && a.pathname !== location.pathname)
            .map((a) => [a.pathname, a.hash.slice(1)]),
        );
        for (const [pathname, id] of anchors)
          assert(
            fs
              .readFileSync(path.join(root, pathname, "index.html"), "utf8")
              .includes('id="' + id + '"'),
          );
        const links = await p.evaluate(() =>
          Array.from(document.links)
            .filter((a) => a.origin === location.origin)
            .map((a) => a.pathname),
        );
        assert(
          links.every((l) => pages.includes(l)),
          "link target " + slug,
        );
        if (
          !(await p.evaluate(
            () => document.documentElement.scrollWidth <= innerWidth,
          ))
        )
          errors.push("overflow " + width + " " + slug);
        if (slug === "/") {
          if (out) {
            fs.mkdirSync(out, { recursive: true });
            await p.screenshot({
              path: path.join(out, "web-" + width + ".png"),
              fullPage: width === 390,
            });
          }
          await p.locator(".shot").scrollIntoViewIfNeeded();
          await p.locator(".shot").evaluate((img) => img.decode());
          for (const i of [0, 1, 2]) {
            await p.locator(".switcher button").nth(i).click();
            await p.locator(".player").click();
            await p.getByRole("button", { name: "Show result" }).click();
            assert(
              await p.getByRole("button", { name: "Reset demo" }).isVisible(),
            );
            await p.locator(".player").click();
          }
          await p.locator("summary").last().click();
          if (width < 820) {
            await p.locator(".menu summary").click();
            assert(await p.locator(".menu nav").isVisible());
          }
        }
        if (width === 1440) {
          const violations = (
            await new AxeBuilder({ page: p })
              .withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa"])
              .analyze()
          ).violations;
          for (const v of violations)
            errors.push([
              slug,
              v.id,
              v.nodes[0].target,
              v.nodes[0].failureSummary,
            ]);
        }
      }
      console.log(width, "10 pages checked");
      await context.close();
    }
    assert.deepEqual(errors, []);
    console.log("Website checks passed.");
  } catch (e) {
    console.error(e);
    process.exitCode = 1;
  } finally {
    if (browser) await browser.close();
    server.close();
  }
});
