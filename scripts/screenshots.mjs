// Captures the README screenshots from running instances with the sample data (see the README, "Sample data").
//   npm install --no-save playwright-core
//   node scripts/screenshots.mjs <English base URL> [Finnish base URL]
// The sample data is written in the default language of the instance, so the English and Finnish screenshots come
// from separate instances (App__DefaultLanguage=en and fi). The English set goes to docs/screenshots/. With a Finnish
// base URL, the same views with the same sample data are also taken in Finnish into docs/screenshots/fi/ (same file
// names), plus docs/screenshots/calendar-day-fi.png for the README. Uses the locally installed Microsoft Edge (set
// BROWSER_CHANNEL=chrome for Google Chrome). The views show next week, which the sample data fills. If the instances
// run with another date than this computer (for example to retake a set for the same week), set SCREENSHOT_DATE to
// their date (YYYY-MM-DD).
import { chromium } from 'playwright-core';
import { mkdir } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';

const [enBase = 'http://localhost:8080', fiBase] = process.argv.slice(2);
const root = fileURLToPath(new URL('../docs/screenshots/', import.meta.url));

const iso = (d) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
const today = process.env.SCREENSHOT_DATE ? new Date(`${process.env.SCREENSHOT_DATE}T12:00:00`) : new Date();
const nextMonday = new Date(today.getFullYear(), today.getMonth(), today.getDate() + ((8 - today.getDay()) % 7 || 7));
const day = (offset) => iso(new Date(nextMonday.getFullYear(), nextMonday.getMonth(), nextMonday.getDate() + offset));
const [monday, tuesday, wednesday, thursday] = [day(0), day(1), day(2), day(3)];

// The texts the script types or clicks, per language.
const languages = {
  en: {
    locale: 'en-GB', out: root,
    title: 'Sprint planning', weekly: 'Weekly', reason: 'Office move', check: 'Show affected bookings',
  },
  fi: {
    locale: 'fi-FI', out: `${root}fi/`,
    title: 'Sprinttisuunnittelu', weekly: 'Viikoittain', reason: 'Toimiston muutto', check: 'Näytä päällekkäiset varaukset',
  },
};

// Date inputs follow the browser's own language, so each language gets its own browser.
const browsers = {};
const browserFor = async (locale) => (browsers[locale] ??= await chromium.launch({ channel: process.env.BROWSER_CHANNEL ?? 'msedge', args: [`--lang=${locale}`] }));
const problems = [];
const desktop = { viewport: { width: 1440, height: 900 } };
const phone = { viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, isMobile: true, hasTouch: true };

async function session(base, email, device = desktop, locale = 'en-GB') {
  const context = await (await browserFor(locale)).newContext({ ...device, locale });
  const page = await context.newPage();
  const tag = `[${base} ${email}]`;
  page.on('console', (m) => { if (m.type() === 'error' || m.type() === 'warning') problems.push(`${tag} console ${m.type()}: ${m.text()}`); });
  page.on('pageerror', (e) => problems.push(`${tag} page error: ${e.message}`));
  page.on('response', (r) => { if (r.status() >= 400) problems.push(`${tag} HTTP ${r.status()} ${r.url()}`); });
  await page.goto(`${base}/login`);
  await page.fill('#email', email);
  await page.fill('#password', 'demo-password');
  await Promise.all([page.waitForURL((u) => !u.pathname.startsWith('/login')), page.click('button.btn-primary[type=submit]')]);
  return { context, page, base };
}

// Interactive pages are ready when the Blazor circuit is connected; give it a moment after loading.
async function open({ page, base }, path, height) {
  await page.setViewportSize({ width: page.viewportSize().width, height: height ?? page.viewportSize().height });
  await page.goto(`${base}${path}`);
  await page.waitForLoadState('networkidle');
  await page.waitForTimeout(1200);
}

async function save({ page }, path, options = {}) {
  await page.waitForTimeout(500);
  await page.screenshot({ path, fullPage: options.fullPage ?? false });
  console.log('saved', path.slice(root.length));
}

async function capture(base, lang) {
  const { locale, out, ...t } = languages[lang];
  await mkdir(out, { recursive: true });

  const employee = await session(base, 'employee@example.com', desktop, locale);
  await open(employee, '/', 1000);
  await employee.page.fill('#f-date', tuesday);
  await employee.page.waitForTimeout(800);
  await employee.page.selectOption('#f-start', String(13 * 60));
  await employee.page.waitForTimeout(800);
  await employee.page.fill('#f-people', '4');
  await employee.page.click('h1');
  await save(employee, `${out}find.png`);

  await open(employee, `/calendar?view=day&date=${thursday}`, 1000);
  await save(employee, `${out}calendar-day.png`);
  if (lang === 'fi') await save(employee, `${root}calendar-day-fi.png`);
  await open(employee, `/calendar?view=week&resource=1&date=${monday}`, 1000);
  await save(employee, `${out}calendar-week.png`);
  await open(employee, `/calendar?view=month&date=${monday}`, 1000);
  await save(employee, `${out}calendar-month.png`);
  await open(employee, '/bookings', 900);
  await save(employee, `${out}my-bookings.png`);

  // A recurring booking: click a free slot in the week view of Pine and choose weekly repetition.
  await open(employee, `/calendar?view=week&resource=2&date=${monday}`, 1000);
  await employee.page.click(`button.cal-slot[aria-label$="10:00"] >> nth=2`);
  await employee.page.waitForSelector('#b-title');
  await employee.page.fill('#b-title', t.title);
  await employee.page.click(`button[aria-pressed]:has-text("${t.weekly}")`);
  await employee.page.waitForTimeout(1000);
  await save(employee, `${out}booking-recurring.png`);

  const admin = await session(base, 'admin@example.com', desktop, locale);
  await open(admin, '/admin/resources', 1000);
  await save(admin, `${out}admin-resources.png`);
  await open(admin, '/admin/schedule', 900);
  await admin.page.fill('#p-reason', t.reason);
  await admin.page.fill('#p-start-date', wednesday);
  await admin.page.waitForTimeout(500);
  await admin.page.fill('#p-end-date', wednesday);
  await admin.page.waitForTimeout(500);
  await admin.page.click(`button:has-text("${t.check}")`);
  await admin.page.waitForSelector('.alert-warn');
  await save(admin, `${out}admin-schedule.png`, { fullPage: true });

  const mobile = await session(base, 'employee@example.com', phone, locale);
  await open(mobile, '/');
  await save(mobile, `${out}mobile-find.png`);
}

await capture(enBase, 'en');
if (fiBase) await capture(fiBase, 'fi');

for (const b of Object.values(browsers)) await b.close();
if (problems.length) {
  console.log('\nProblems:\n' + problems.join('\n'));
  process.exitCode = 1;
}
