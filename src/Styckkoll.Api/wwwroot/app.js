const main = document.querySelector('#main');
const message = document.querySelector('#message');
const syncButton = document.querySelector('#sync');
let tab = 'start';
let data;
let messageTimer;

const escapeHtml = value => String(value ?? '').replace(/[&<>"']/g, char =>
  ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[char]);
const money = value => value == null ? 'Saknas' :
  `${Number(value).toLocaleString('sv-SE', { minimumFractionDigits: 2, maximumFractionDigits: 2 })} kr`;
const amount = value => value == null ? 'Saknas' : Number(value).toLocaleString('sv-SE', { maximumFractionDigits: 3 });
const today = () => {
  const date = new Date();
  return `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}-${String(date.getDate()).padStart(2, '0')}`;
};
const notice = text => {
  message.textContent = text;
  clearTimeout(messageTimer);
  messageTimer = setTimeout(() => { message.textContent = ''; }, 7000);
};

async function request(path, method = 'GET', body) {
  const response = await fetch(path, {
    method,
    ...(body === undefined ? {} : { headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) })
  });
  if (!response.ok) {
    const error = await response.json().catch(() => null);
    throw new Error(error?.detail || error?.title || `Anropet misslyckades (${response.status}).`);
  }
  const text = await response.text();
  return text ? JSON.parse(text) : null;
}

async function load() {
  main.setAttribute('aria-busy', 'true');
  try {
    const [articles, products, unmatched, reports, stock, settings] = await Promise.all([
      request('/api/articles'), request('/api/products'), request('/api/unmatched'),
      request('/api/reports'), request('/api/stock'), request('/api/settings')
    ]);
    data = { articles, products, unmatched, reports, stock, settings };
    document.querySelector('#last-sync').textContent = settings.lastSync
      ? `Senast synkad ${new Date(settings.lastSync).toLocaleString('sv-SE')}` : 'Inte synkat ännu';
    document.querySelector('#demo-label').hidden = !settings.isDemo;
    syncButton.disabled = settings.isDemo;
    syncButton.title = settings.isDemo ? 'Synkning är avstängd för demodata.' : '';
    document.querySelector('#unmatched-count').textContent = unmatched.length || '';
    render();
  } catch (error) {
    main.innerHTML = `<h1>Uppgifterna kunde inte hämtas</h1><p>${escapeHtml(error.message)}</p><button type="button" data-action="reload">Försök igen</button>`;
  } finally {
    main.setAttribute('aria-busy', 'false');
  }
}

function warningList(warnings) {
  if (!warnings.length) return '';
  return `<div class="notice" role="note"><strong>Underlag behöver granskas</strong>${warnings.map(w => `<p>${escapeHtml(w)}</p>`).join('')}</div>`;
}

function source(purchase) {
  if (!purchase) return 'Inget inköp';
  const booked = purchase.booked === true ? 'bokförd' : purchase.booked === false ? 'obokförd' : 'bokföringsstatus okänd';
  return `${escapeHtml(purchase.supplier)}, ${escapeHtml(purchase.invoiceNumber || 'utan fakturanummer')}, ${escapeHtml(purchase.date)} (${booked})`;
}

function productTable(products) {
  if (!products.length) return '<p>Inga produkter ännu. Skapa en produkt eller importera ett kalkylblad.</p>';
  return `<div class="table-wrap"><table><thead><tr><th>Produkt</th><th>Pris</th><th>Material idag</th><th>Täckningsbidrag</th></tr></thead><tbody>
    ${products.map(p => `<tr><td>${escapeHtml(p.product)} ${p.containsUnbookedOrUnknown ? '<span class="tag">obokfört/osäkert</span>' : ''}</td>
      <td class="number">${money(p.priceSek)}</td><td class="number">${money(p.costSek)}</td>
      <td class="number">${money(p.contributionSek)}${p.contributionPercent == null ? '' : ` · ${amount(p.contributionPercent)} %`}</td></tr>`).join('')}
  </tbody></table></div>`;
}

function priceTable(changes) {
  if (!changes.length) return '<p>Ingen jämförbar prisändring finns. Koppla minst två inköp från samma leverantör till en artikel i ett publicerat recept.</p>';
  return `<div class="table-wrap"><table><thead><tr><th>Artikel och produkt</th><th>Föregående</th><th>Senaste</th><th>Snitt 12 månader</th><th>Ändring</th><th>Påverkan / produkt</th><th>Andel av TB</th></tr></thead><tbody>
    ${changes.map(c => `<tr><td>${escapeHtml(c.article)}<br><span class="muted">${escapeHtml(c.product)}</span>
      ${c.alert ? '<br><span class="tag alert">Över larmgräns</span>' : ''}
      ${c.differentPurchaseSizes ? '<br><span class="tag">Olika köpstorlek</span>' : ''}</td>
      <td>${money(c.previous.unitPriceSek)}<br><small>${source(c.previous)}, ${amount(c.previous.quantity)} st/enheter</small></td>
      <td>${money(c.latest.unitPriceSek)}<br><small>${source(c.latest)}, ${amount(c.latest.quantity)} st/enheter</small></td>
      <td class="number">${money(c.average12Months)}</td><td class="number">${c.changePercent == null ? 'Saknas' : `${amount(c.changePercent)} %`}</td>
      <td class="number">${money(c.impactSek)}</td><td class="number">${c.contributionPercent == null ? 'Saknas' : `${amount(c.contributionPercent)} %`}</td></tr>`).join('')}
  </tbody></table></div>`;
}

function startView() {
  const product = data.reports.products.find(p => p.costSek != null) || data.reports.products[0];
  const costs = product?.lines.filter(line => line.costSek != null) || [];
  const maxCost = Math.max(0, ...costs.map(line => line.costSek));
  const completeBreakdown = product?.costSek != null;
  return `<h1 class="visually-hidden">Start</h1><p class="intro start-note">${data.settings.isDemo ? 'Exempeldata: fiktiva fakturor och priser för att visa hur verktyget fungerar.' : 'Styckkoll läser från Accounted men skriver inte dit.'}</p>
    ${warningList(data.reports.warnings)}
    <div class="hero">
      <section class="hero-main">
        ${product ? `<h2>${escapeHtml(product.product)} ${product.costSek == null ? 'saknar säker materialkostnad' : `kostar <em>${money(product.costSek)}</em> i material om du bygger idag`}</h2>
        <p>${product.lastConsumption?.costSek == null ? 'Ingen säker kostnad för senaste förbrukade enheten finns ännu.' :
          `Senaste förbrukade enheten: ${money(product.lastConsumption.costSek)}${product.lastConsumption.estimated ? ' ≈' : ''}.`}
          ${product.containsUnbookedOrUnknown ? '<br>Underlaget innehåller obokförda eller osäkra fakturor.' : ''}</p>
        <div class="hero-figures"><div><span>Pris exkl. moms</span><strong>${money(product.priceSek)}</strong></div>
          <div><span>Täckningsbidrag</span><strong>${money(product.contributionSek)}</strong></div>
          <div><span>TB-grad</span><strong>${product.contributionPercent == null ? 'Saknas' : `${amount(product.contributionPercent)} %`}</strong></div></div>` :
          '<h2>Materialkostnad med koll på underlaget</h2><p>Skapa eller importera en produkt för att komma igång.</p>'}
      </section>
      <section class="section breakdown"><h2>Vart pengarna går${product ? ` i ${escapeHtml(product.product)}` : ''}</h2>
        ${completeBreakdown && costs.length ? `<div class="bars">${costs.map(line => `<div class="bar" title="${source(line.purchase)}">
          <span>${escapeHtml(line.article)}</span><span class="bar-track"><i style="width:${maxCost ? Math.max(0, line.costSek / maxCost * 100) : 0}%"></i></span>
          <span>${money(line.costSek)}</span></div>`).join('')}</div>` : '<p class="muted">Publicera ett recept och koppla alla nödvändiga inköp för att visa kostnadsfördelningen.</p>'}
      </section>
    </div>
    <div class="overview-grid"><section class="section"><h2>Största prisändringarna</h2>${priceTable(data.reports.priceChanges.slice(0, 3))}</section>
      <section class="section connect-summary"><div><h2>Att koppla</h2><p class="muted">Radtexter utan artikel räknas inte som material förrän de kopplas.</p></div>
      <strong>${data.unmatched.length}</strong><button type="button" data-action="show-match">Koppla rader</button></section></div>
    <section class="section"><h2>Produkter</h2>${productTable(data.reports.products)}</section>`;
}

function articleOptions(selected, includeEmpty = true) {
  return `${includeEmpty ? '<option value="">Ej material</option>' : '<option value="">Välj artikel</option>'}` +
    data.articles.map(a => `<option value="${a.id}" ${a.id === selected ? 'selected' : ''}>${escapeHtml(a.name)} (${escapeHtml(a.unit)})</option>`).join('');
}

function matchView() {
  return `<h1>Att koppla</h1><p class="intro">Koppla leverantörens radtext till material, eller markera raden som ej material. Även avlästa inkorgsunderlag visas här, men de räknas inte som inköp.</p>
    <section class="section"><h2>Ny materialartikel</h2>
      <form class="inline" data-form="article"><label>Namn<input name="name" required></label>
      <label>Enhet<input name="unit" placeholder="t.ex. st" required></label>
      <label><span>Lagerförs</span><input name="stocked" type="checkbox" checked></label><button>Skapa artikel</button></form></section>
    <section class="section"><h2>Omatchade rader</h2>
      ${data.unmatched.length ? data.unmatched.map((row, i) => `<form class="inline match-row" data-form="match" data-index="${i}">
        <p><strong>${escapeHtml(row.description)}</strong><br><span class="muted">${escapeHtml(row.supplier)} · ${row.count} rader</span></p>
        <label>Artikel<select name="articleId">${articleOptions(null)}</select></label>
        <label>Enhetsfaktor<input name="factor" type="number" min="0.000001" step="any" value="1" required></label><button>Spara koppling</button></form>`).join('<hr>') :
        '<p>Inga rader väntar på koppling. Synka för att hämta nya underlag.</p>'}
    </section>`;
}

function recipeRow(line) {
  return `<tr data-article="${line.articleId}" data-status="${escapeHtml(line.sourceStatus || '')}"><td>${escapeHtml(line.name)} (${escapeHtml(line.unit)})</td>
    <td><input aria-label="Antal ${escapeHtml(line.name)}" name="quantity" type="number" min="0.000001" step="any" required value="${line.quantity}"></td>
    <td><input aria-label="Spill ${escapeHtml(line.name)}" name="waste" type="number" min="0" step="any" required value="${line.wastePercent}"></td>
    <td><input aria-label="Inkludera ${escapeHtml(line.name)}" name="included" type="checkbox" ${line.included ? 'checked' : ''}></td>
    <td>${escapeHtml(line.sourceStatus || '')}</td><td><button type="button" data-action="remove-line">Ta bort rad</button></td></tr>`;
}

function recipeLines(form) {
  return [...form.querySelectorAll('tbody tr')].map(row => ({ articleId: Number(row.dataset.article),
    quantity: Number(row.querySelector('[name=quantity]').value), wastePercent: Number(row.querySelector('[name=waste]').value),
    included: row.querySelector('[name=included]').checked, sourceStatus: row.dataset.status || null }));
}

function productsView() {
  return `<h1>Produkter och recept</h1><p class="intro">Ändringar sparas som utkast. Ett publicerat recept gäller från publiceringsdagen och låses för historiken.</p>
    ${warningList(data.reports.warnings)}
    <section class="section"><h2>Ny produkt</h2>
      <form class="inline" data-form="new-product"><label>Namn<input name="name" required></label>
      <label>Listpris exkl. moms<input name="price" type="number" min="0" step="any"></label>
      <label>Förbrukning<select name="consume"><option value="both">Bygge och försäljning</option><option value="build">Endast bygge</option><option value="paid_order">Endast betald försäljning</option></select></label>
      <button>Skapa produkt</button></form></section>
    <section class="section"><h2>Produktregister</h2>${data.products.length ? data.products.map(p => {
      const report = data.reports.products.find(r => r.productId === p.id);
      return `<details><summary>${escapeHtml(p.name)} · ${p.validFrom ? `recept från ${escapeHtml(p.validFrom)}` : p.recipeId ? 'utkast' : 'inget recept'}</summary>
      <div class="detail-content"><p>Material idag: <strong>${money(report?.costSek)}</strong> · Pris: ${money(report?.priceSek)} · TB: ${money(report?.contributionSek)}</p>
      <p>Senaste förbrukade enheten: ${money(report?.lastConsumption?.costSek)}${report?.lastConsumption?.estimated ? ' ≈' : ''}${report?.lastConsumption?.date ? ` (${escapeHtml(report.lastConsumption.date)})` : ''}</p>
      ${report?.lines.length ? `<h3>Kostnadsfördelning för gällande recept</h3><div class="table-wrap"><table><thead><tr><th>Material</th><th>Antal inkl. spill</th><th>Styckpris inkl. frakt</th><th>Kostnad</th><th>Underlag</th></tr></thead>
      <tbody>${report.lines.map(line => `<tr><td>${escapeHtml(line.article)}</td><td class="number">${amount(line.quantity)} ${escapeHtml(line.unit)}</td><td class="number">${money(line.unitCostSek)}</td><td class="number">${money(line.costSek)}</td><td>${source(line.purchase)}</td></tr>`).join('')}</tbody></table></div>` : ''}
      <form class="inline" data-form="product" data-id="${p.id}">
        <label>Namn<input name="name" required value="${escapeHtml(p.name)}"></label>
        <label>Listpris exkl. moms<input name="price" type="number" min="0" step="any" value="${p.listPriceSek ?? ''}"></label>
        <label>Accounted säljartikel<input name="accounted" list="sales-${p.id}" value="${escapeHtml(p.accountedArticleId || '')}"><datalist id="sales-${p.id}"></datalist></label>
        <button type="button" data-action="load-sales" ${data.settings.isDemo ? 'disabled title="Ej tillgängligt i demoläge"' : ''}>Hämta säljartiklar</button>
        <label>Förbrukning<select name="consume">${[['both','Bygge och försäljning'],['build','Endast bygge'],['paid_order','Endast betald försäljning']].map(([v, label]) => `<option value="${v}" ${p.consumeOn === v ? 'selected' : ''}>${label}</option>`).join('')}</select></label><button>Spara produkt</button>
      </form>
      <h3>Recept ${p.version ? `version ${p.version}` : ''}</h3>
      <form data-form="recipe" data-id="${p.id}"><div class="table-wrap"><table><thead><tr><th>Material</th><th>Antal</th><th>Spill %</th><th>Ingår</th><th>Källstatus</th><th></th></tr></thead>
      <tbody>${p.lines.map(recipeRow).join('')}</tbody></table></div>
      <div class="actions"><label>Lägg till artikel<select name="addArticle">${articleOptions(null, false)}</select></label>
      <button type="button" data-action="add-line">Lägg till rad</button><button>Spara som utkast</button>
      ${p.recipeId && !p.validFrom ? `<button type="button" data-action="publish" data-product="${p.id}" data-recipe="${p.recipeId}">Publicera utkast</button>` : ''}</div></form>
      <p class="muted">Uteslutna rader påverkar inte kostnaden. Kontrollera särskilt rader märkta borttagna innan publicering.</p>
      <form class="inline" data-form="build" data-id="${p.id}"><label>Antal byggda<input name="quantity" type="number" min="1" step="1" value="1" required></label>
      <label>Datum<input name="date" type="date" max="${today()}" value="${today()}" required></label><button>Markera byggd</button></form>
      </div></details>`;
    }).join('') : '<p>Inga produkter finns ännu.</p>'}</section>`;
}

function stockView() {
  return `<h1>Lager</h1><p class="intro">FIFU-värde beräknat från matchade inköp och förbrukning. Inventering gäller efter dagens övriga händelser.</p>
    ${warningList(data.stock.warnings)}
    <section class="section"><h2>Lagerartiklar</h2>${data.stock.stock.length ? `<div class="table-wrap"><table><thead><tr>
    <th>Artikel</th><th>Saldo</th><th>Värde</th><th>Senaste inköp</th><th>Inventeringsdifferenser</th><th>Inventera</th></tr></thead><tbody>
    ${data.stock.stock.map(a => `<tr><td>${escapeHtml(a.article)} ${a.estimated ? '<span class="tag">≈ uppskattat</span>' : ''}</td>
      <td class="number">${amount(a.quantity)} ${escapeHtml(a.unit)}</td><td class="number">${money(a.valueSek)}</td>
      <td>${a.latestPurchase ? `${money(a.latestPurchase.unitCostSek)}<br><small>${source(a.latestPurchase)} · ${a.daysSincePurchase} dagar sedan</small>` : 'Saknas'}</td>
      <td>${a.differences.length ? a.differences.map(d => `${escapeHtml(d.date)}: ${amount(d.quantity)} ${escapeHtml(a.unit)}, ${money(d.value)}${d.estimated ? ' ≈' : ''}`).join('<br>') : '–'}</td>
      <td><form class="inline" data-form="count" data-id="${a.articleId}"><label>Antal<input name="quantity" type="number" min="0" step="any" required></label>
      <label>Datum<input name="date" type="date" max="${today()}" value="${today()}" required></label><button>Spara</button></form></td></tr>`).join('')}</tbody></table></div>` :
      '<p>Skapa en lagerförd artikel för att börja.</p>'}</section>`;
}

function settingsView() {
  return `<h1>Inställningar</h1><p class="intro">Ställ in när en prishöjning ska markeras.</p><section class="section">
    <form class="inline" data-form="settings">
      <label>Kronor per produkt<input name="amount" type="number" min="0" step="any" required value="${data.settings.alertKrPerProduct}"></label>
      <label>Andel av täckningsbidrag %<input name="percent" type="number" min="0" step="any" required value="${data.settings.alertPctOfMargin}"></label>
      <button>Spara inställningar</button>
    </form><p class="muted">API-nyckeln ställs in i serverns miljö och visas aldrig här.</p></section>`;
}

function render() {
  const views = { start: startView, match: matchView, prices: () => `<h1>Prisändringar</h1><p class="intro">Jämförelse med föregående inköp från samma leverantör, exklusive frakt.</p>${warningList(data.reports.warnings)}<section class="section">${priceTable(data.reports.priceChanges)}</section>`,
    products: productsView, stock: stockView, settings: settingsView };
  main.innerHTML = views[tab]();
}

document.querySelector('nav').addEventListener('click', event => {
  const button = event.target.closest('[data-tab]');
  if (!button || !data) return;
  tab = button.dataset.tab;
  document.querySelectorAll('nav [data-tab]').forEach(item => item.removeAttribute('aria-current'));
  button.setAttribute('aria-current', 'page');
  render();
  main.focus();
});

syncButton.addEventListener('click', async () => {
  syncButton.disabled = true;
  syncButton.textContent = 'Synkar …';
  try {
    const result = await request('/api/sync', 'POST', {});
    await load();
    notice(`Synk klar: ${result.supplierInvoices} leverantörsfakturor och ${result.inboxItems} inkorgsunderlag.`);
  } catch (error) { notice(error.message); }
  finally { syncButton.disabled = Boolean(data?.settings.isDemo); syncButton.textContent = 'Synka med Accounted'; }
});

main.addEventListener('click', async event => {
  const button = event.target.closest('[data-action]');
  if (!button) return;
  const form = button.closest('form');
  if (button.dataset.action === 'reload') return load();
  if (button.dataset.action === 'show-match') {
    document.querySelector('nav [data-tab="match"]').click();
    return;
  }
  if (button.dataset.action === 'remove-line') return button.closest('tr').remove();
  if (button.dataset.action === 'load-sales') {
    button.disabled = true;
    try {
      const articles = await request('/api/accounted-articles');
      const list = form.querySelector('datalist');
      list.replaceChildren(...articles.map(article => {
        const option = document.createElement('option');
        option.value = article.id;
        option.label = `${article.name}${article.article_number ? ` (${article.article_number})` : ''}`;
        return option;
      }));
      notice(`${articles.length} säljartiklar hämtades. Välj en i fältet.`);
    } catch (error) { notice(error.message); }
    finally { button.disabled = false; }
    return;
  }
  if (button.dataset.action === 'add-line') {
    const id = Number(form.elements.addArticle.value);
    const article = data.articles.find(a => a.id === id);
    if (!article) return notice('Välj en artikel.');
    if (form.querySelector(`tr[data-article="${id}"]`)) return notice('Artikeln finns redan i receptet.');
    form.querySelector('tbody').insertAdjacentHTML('beforeend', recipeRow({ articleId: id, name: article.name, unit: article.unit, quantity: 1, wastePercent: 0, included: true }));
  }
  if (button.dataset.action === 'publish') {
    const excluded = [...form.querySelectorAll('tbody tr')].filter(row => !row.querySelector('[name=included]').checked).length;
    if (!form.reportValidity()) return;
    if (!confirm(`Spara och publicera receptet från idag? ${excluded} rader är uteslutna. Kontrollera att borttagna delar är rätt hanterade.`)) return;
    button.disabled = true;
    try {
      await request(`/api/products/${button.dataset.product}/recipe`, 'PUT', { lines: recipeLines(form) });
      await request(`/api/products/${button.dataset.product}/recipes/${button.dataset.recipe}/publish`, 'POST', {});
      await load(); notice('Receptet publicerades.');
    } catch (error) { notice(error.message); button.disabled = false; }
  }
});

main.addEventListener('submit', async event => {
  event.preventDefault();
  const form = event.target;
  const button = form.querySelector('button:not([type=button])');
  if (button) button.disabled = true;
  const values = new FormData(form);
  try {
    switch (form.dataset.form) {
      case 'article':
        await request('/api/articles', 'POST', { name: values.get('name'), unit: values.get('unit'), stocked: values.has('stocked') }); break;
      case 'match': {
        const row = data.unmatched[Number(form.dataset.index)];
        await request('/api/aliases', 'PUT', { supplierKey: row.supplierKey, pattern: row.description,
          articleId: values.get('articleId') ? Number(values.get('articleId')) : null, factor: Number(values.get('factor')) }); break;
      }
      case 'new-product':
      case 'product': {
        const existing = data.products.find(p => p.id === Number(form.dataset.id));
        const payload = { name: values.get('name'), parentProductId: existing?.parentProductId ?? null,
          accountedArticleId: values.get('accounted') || null, listPriceSek: values.get('price') === '' ? null : Number(values.get('price')),
          consumeOn: values.get('consume') };
        await request(existing ? `/api/products/${existing.id}` : '/api/products', existing ? 'PUT' : 'POST', payload); break;
      }
      case 'recipe': {
        await request(`/api/products/${form.dataset.id}/recipe`, 'PUT', { lines: recipeLines(form) }); break;
      }
      case 'build':
        await request('/api/builds', 'POST', { productId: Number(form.dataset.id), quantity: Number(values.get('quantity')), date: values.get('date'), note: null }); break;
      case 'count':
        await request('/api/stock-counts', 'PUT', { articleId: Number(form.dataset.id), quantity: Number(values.get('quantity')), date: values.get('date') }); break;
      case 'settings':
        await request('/api/settings', 'PUT', { alertKrPerProduct: Number(values.get('amount')), alertPctOfMargin: Number(values.get('percent')) }); break;
    }
    await load(); notice('Ändringen sparades.');
  } catch (error) { notice(error.message); if (button) button.disabled = false; }
});

load();
