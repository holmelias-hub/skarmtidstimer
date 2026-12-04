'use strict';
/* Skärmtidstimer – föräldrarnas telefonapp.
   Pratar direkt med Supabase. Radnivåskyddet i databasen gör att man bara ser sina egna barn. */

const SUPABASE_URL = 'https://yotpgbwjaafuhplfyzjw.supabase.co';
const SUPABASE_KEY = 'sb_publishable_qLlyKIGKJU44VHrD9BaOWA_TeRd7Lpp';
const UPPDATERA_MS = 15000;
const ONLINE_GRANS_MS = 90000;

window.appStartad = true;
const db = supabase.createClient(SUPABASE_URL, SUPABASE_KEY, {
  auth: { persistSession: true, autoRefreshToken: true, detectSessionInUrl: true },
});

const $ = (sel, rot = document) => rot.querySelector(sel);
const vy = $('#vy');
let data = { barn: [], datorer: [], anvandning: [], andringar: [] };
let session = null;
let timer = null;

// ---------------------------------------------------------------- Hjälp

function idag() {
  const d = new Date();
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}
function arHelg() { const g = new Date().getDay(); return g === 0 || g === 6; }

function esc(s) {
  return String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}

function minText(m) {
  m = Math.max(0, Math.round(m));
  if (m < 60) return `${m} min`;
  const h = Math.floor(m / 60), r = m % 60;
  return r ? `${h} h ${r} min` : `${h} h`;
}

function klockslag(iso) {
  return new Date(iso).toLocaleTimeString('sv-SE', { hour: '2-digit', minute: '2-digit' });
}

let meddelandeTimer;
function visaMeddelande(text) {
  const el = $('#meddelande');
  el.textContent = text;
  el.hidden = false;
  clearTimeout(meddelandeTimer);
  meddelandeTimer = setTimeout(() => { el.hidden = true; }, 3500);
}

function felText(fel) {
  const m = fel?.message || String(fel);
  if (/Invalid login credentials/i.test(m)) return 'Fel e-post eller lösenord.';
  if (/Email not confirmed/i.test(m)) return 'Bekräfta först din e-post via länken du fått.';
  if (/Password should be at least/i.test(m)) return 'Lösenordet måste ha minst 6 tecken.';
  if (/already registered/i.test(m)) return 'Det finns redan ett konto med den e-postadressen. Logga in i stället.';
  if (/Failed to fetch|NetworkError|Load failed/i.test(m)) return 'Ingen kontakt med servern. Kontrollera internet.';
  return m;
}

/** Urtavla: röd sektor från kl. 12 som minskar medurs. Hela varvet = 60 minuter. */
function urtavla(kvarMin, storlek = 104) {
  const c = 50, r = 44;
  const andel = Math.max(0, Math.min(1, kvarMin / 60));
  let sektor = '';
  if (andel >= 0.999) sektor = `<circle cx="${c}" cy="${c}" r="${r}" fill="var(--rod)"/>`;
  else if (andel > 0) {
    const v = andel * 2 * Math.PI;
    // Sektorn ligger moturs från kl. 12 (så att den krymper medurs mot noll).
    const x = c - r * Math.sin(v), y = c - r * Math.cos(v);
    const stor = andel > 0.5 ? 1 : 0;
    sektor = `<path d="M${c},${c} L${c},${c - r} A${r},${r} 0 ${stor} 0 ${x.toFixed(2)},${y.toFixed(2)} Z" fill="var(--rod)"/>`;
  }
  let streck = '';
  for (let i = 0; i < 60; i++) {
    const v = i / 60 * 2 * Math.PI, lang = i % 5 === 0;
    const r1 = lang ? 37 : 40.5;
    streck += `<line x1="${(c + r1 * Math.sin(v)).toFixed(2)}" y1="${(c - r1 * Math.cos(v)).toFixed(2)}" x2="${(c + 43 * Math.sin(v)).toFixed(2)}" y2="${(c - 43 * Math.cos(v)).toFixed(2)}" stroke="var(--kant)" stroke-width="${lang ? 1.6 : 0.7}" stroke-linecap="round"/>`;
  }
  return `<svg viewBox="0 0 100 100" width="${storlek}" height="${storlek}" aria-hidden="true">
    <circle cx="${c}" cy="${c}" r="${r + 2}" fill="#fff" stroke="var(--kant)" stroke-width="4"/>
    ${sektor}${streck}<circle cx="${c}" cy="${c}" r="3" fill="var(--kant)"/></svg>`;
}

// ---------------------------------------------------------------- Beräkning (samma regler som datorn)

function status(barn) {
  const dag = idag();
  const anvSek = data.anvandning.filter(u => u.child_id === barn.id && u.day === dag).reduce((s, u) => s + u.seconds, 0);
  const andr = data.andringar.find(o => o.child_id === barn.id && o.day === dag);
  const bas = arHelg() ? barn.weekend_minutes : barn.weekday_minutes;
  const extra = andr?.extra_minutes ?? 0;
  const last = andr?.locked ?? false;
  const tillatet = Math.max(0, bas + extra);
  const anvMin = anvSek / 60;
  const kvar = last ? 0 : Math.max(0, tillatet - anvMin);
  return { bas, extra, last, tillatet, anvMin, kvar };
}

// ---------------------------------------------------------------- Data

async function hamta() {
  const dag = idag();
  const [b, d, u, o] = await Promise.all([
    db.from('children').select('*').order('created_at'),
    db.from('devices').select('id, child_id, name, last_seen, created_at').order('created_at'),
    db.from('daily_usage').select('child_id, device_id, day, seconds').eq('day', dag),
    db.from('day_overrides').select('*').eq('day', dag),
  ]);
  for (const r of [b, d, u, o]) if (r.error) throw r.error;
  data = { barn: b.data, datorer: d.data, anvandning: u.data, andringar: o.data };
}

let harData = false;
async function uppdatera(tyst = true) {
  if (!session) return;
  try {
    await hamta();
    harData = true;
    visaLista();
  } catch (e) {
    console.warn(e);
    if (!harData) visaFel(e);          // inget att visa än – visa felet i stället för "Laddar …"
    else if (!tyst) visaMeddelande(felText(e));
  }
}

function visaFel(e) {
  vy.innerHTML = `
    <section class="kort">
      <h2 style="margin-top:0">Något gick fel</h2>
      <div class="fel">${esc(felText(e))}</div>
      <p class="info">Kontrollera internet och försök igen. Står det något om behörighet (permission) behöver databasskriptet köras igen.</p>
      <button class="primar bred" id="igen">Försök igen</button>
    </section>`;
  $('#igen').addEventListener('click', () => { vy.innerHTML = '<p class="laddar">Laddar …</p>'; uppdatera(false); });
}

async function rpc(namn, args, klart) {
  const { data: svar, error } = await db.rpc(namn, args);
  if (error) { visaMeddelande(felText(error)); return null; }
  if (klart) visaMeddelande(klart);
  await uppdatera(false);
  return svar ?? true;
}

// ---------------------------------------------------------------- Vyer

function visaInloggning(fel = '') {
  $('#loggaUt').hidden = true;
  vy.innerHTML = `
    <section class="kort">
      <h2 style="margin-top:0">Logga in</h2>
      <p class="info">Logga in med ditt föräldrakonto för att se och styra barnens skärmtid.</p>
      ${fel ? `<div class="fel">${esc(fel)}</div>` : ''}
      <form id="inloggning" autocomplete="on">
        <label for="epost">E-post</label>
        <input id="epost" type="email" autocomplete="username" required>
        <label for="losen">Lösenord</label>
        <input id="losen" type="password" autocomplete="current-password" minlength="6" required>
        <div class="knapprad tva" style="margin-top:18px">
          <button type="button" id="skapaKonto">Skapa konto</button>
          <button type="submit" class="primar">Logga in</button>
        </div>
      </form>
      <button class="lank" id="glomt" style="margin-top:8px">Glömt lösenordet?</button>
    </section>`;

  $('#inloggning').addEventListener('submit', async e => {
    e.preventDefault();
    const { error } = await db.auth.signInWithPassword({ email: $('#epost').value.trim(), password: $('#losen').value });
    if (error) visaInloggning(felText(error));
  });
  $('#skapaKonto').addEventListener('click', async () => {
    const email = $('#epost').value.trim(), password = $('#losen').value;
    if (!email || password.length < 6) { visaInloggning('Skriv e-post och ett lösenord med minst 6 tecken först.'); return; }
    const { data: svar, error } = await db.auth.signUp({ email, password, options: { emailRedirectTo: location.origin + location.pathname } });
    if (error) { visaInloggning(felText(error)); return; }
    if (!svar.session) visaInloggning('Kontot är skapat. Öppna länken i mejlet du fått för att bekräfta det, och logga sedan in här.');
  });
  $('#glomt').addEventListener('click', async () => {
    const email = $('#epost').value.trim();
    if (!email) { visaInloggning('Skriv din e-post först.'); return; }
    const { error } = await db.auth.resetPasswordForEmail(email, { redirectTo: location.origin + location.pathname });
    visaInloggning(error ? felText(error) : 'Om kontot finns har vi skickat ett mejl med en länk för att välja nytt lösenord.');
  });
}

function visaLista() {
  $('#loggaUt').hidden = false;
  if (dialogOppen()) uppdateraOppenDialog();
  if (!data.barn.length) {
    vy.innerHTML = `
      <section class="kort">
        <h2 style="margin-top:0">Välkommen!</h2>
        <p class="info">Börja med att lägga till ett barn. Sedan kopplar du barnets dator med en kod.</p>
        <button class="primar bred" id="laggTill">Lägg till barn</button>
      </section>`;
    $('#laggTill').addEventListener('click', dialogNyttBarn);
    return;
  }

  const nu = Date.now();
  vy.innerHTML = data.barn.map(b => {
    const s = status(b);
    const datorer = data.datorer.filter(d => d.child_id === b.id);
    const kvarText = s.last ? 'Låst' : s.kvar <= 0 ? 'Tiden är slut' : `${minText(s.kvar)} kvar`;
    const extraText = s.extra ? ` (${s.bas} ${s.extra > 0 ? '+' : '−'} ${Math.abs(s.extra)} extra)` : '';
    return `
      <section class="kort" data-barn="${b.id}">
        <div class="barn-topp">
          ${urtavla(s.kvar)}
          <div>
            <p class="barn-namn">${esc(b.name)}</p>
            <p class="kvar ${s.kvar <= 0 ? 'slut' : ''}">${kvarText}</p>
            <p class="detalj">Använt ${minText(s.anvMin)} av ${minText(s.tillatet)}${extraText}</p>
          </div>
        </div>
        <ul class="datorer">
          ${datorer.length ? datorer.map(d => {
            const pa = d.last_seen && nu - new Date(d.last_seen).getTime() < ONLINE_GRANS_MS;
            return `<li><span class="prick ${pa ? 'pa' : ''}"></span>${esc(d.name)} · ${pa ? 'används nu' : d.last_seen ? 'senast ' + klockslag(d.last_seen) : 'inte ansluten ännu'}</li>`;
          }).join('') : '<li>Ingen dator kopplad än – öppna Inställningar.</li>'}
        </ul>
        <div class="knapprad">
          <button data-extra="15">+15 min</button>
          <button data-extra="30">+30 min</button>
          <button data-extra="60">+60 min</button>
        </div>
        <div class="knapprad tva">
          ${s.last ? '<button class="primar" data-las="false">Lås upp</button>' : '<button class="rod" data-las="true">Lås nu</button>'}
          <button data-installningar>Inställningar</button>
        </div>
      </section>`;
  }).join('') + `<button class="bred" id="laggTill" style="margin-top:6px">Lägg till barn</button>
    <p class="info" style="text-align:center">Uppdateras automatiskt. Datorerna hämtar ändringar inom ungefär 20 sekunder.</p>`;

  $('#laggTill').addEventListener('click', dialogNyttBarn);
  vy.querySelectorAll('[data-barn]').forEach(kort => {
    const id = kort.dataset.barn;
    const barn = data.barn.find(b => b.id === id);
    kort.querySelectorAll('[data-extra]').forEach(k => k.addEventListener('click', () => {
      const m = Number(k.dataset.extra);
      rpc('add_extra_time', { p_child: id, p_day: idag(), p_minutes: m }, `${barn.name} fick ${m} minuter extra.`);
    }));
    kort.querySelector('[data-las]').addEventListener('click', e => {
      const las = e.currentTarget.dataset.las === 'true';
      rpc('set_locked', { p_child: id, p_day: idag(), p_locked: las }, las ? `${barn.name}s dator låses.` : `${barn.name}s dator låses upp.`);
    });
    kort.querySelector('[data-installningar]').addEventListener('click', () => dialogInstallningar(id));
  });
}

// ---------------------------------------------------------------- Dialoger

let oppenDialog = null;
function dialogOppen() { return !$('#dialog').hidden; }
function oppnaDialog(html, efter) {
  $('#dialogInnehall').innerHTML = html;
  $('#dialog').hidden = false;
  efter?.();
}
function stangDialog() { $('#dialog').hidden = true; oppenDialog = null; }
$('#dialog').addEventListener('click', e => { if (e.target.id === 'dialog') stangDialog(); });
function uppdateraOppenDialog() { /* inställningar ritas om bara när användaren öppnar dem igen */ }

function stegare(id, etikett, varde) {
  return `<div class="stegrad"><span class="etikett">${etikett}</span>
    <span class="steg"><button type="button" data-steg="${id}" data-d="-15" aria-label="Minska">−</button>
    <output id="${id}" data-varde="${varde}">${minText(varde)}</output>
    <button type="button" data-steg="${id}" data-d="15" aria-label="Öka">+</button></span></div>`;
}
function kopplaStegare(rot) {
  rot.querySelectorAll('[data-steg]').forEach(k => k.addEventListener('click', () => {
    const ut = $('#' + k.dataset.steg, rot);
    const v = Math.max(0, Math.min(720, Number(ut.dataset.varde) + Number(k.dataset.d)));
    ut.dataset.varde = v;
    ut.textContent = minText(v);
  }));
}

function dialogNyttBarn() {
  oppnaDialog(`
    <h2>Lägg till barn</h2>
    <form id="nyttBarn">
      <label for="namn">Namn</label>
      <input id="namn" maxlength="40" required autocomplete="off">
      ${stegare('vardag', 'Vardagar (mån–fre)', 60)}
      ${stegare('helg', 'Helger (lör–sön)', 120)}
      <div class="knapprad tva" style="margin-top:16px">
        <button type="button" id="avbryt">Avbryt</button>
        <button type="submit" class="primar">Spara</button>
      </div>
    </form>`, () => {
    const rot = $('#dialogInnehall');
    kopplaStegare(rot);
    $('#avbryt').addEventListener('click', stangDialog);
    $('#nyttBarn').addEventListener('submit', async e => {
      e.preventDefault();
      const { error } = await db.from('children').insert({
        name: $('#namn').value.trim(),
        weekday_minutes: Number($('#vardag').dataset.varde),
        weekend_minutes: Number($('#helg').dataset.varde),
      });
      if (error) { visaMeddelande(felText(error)); return; }
      stangDialog();
      visaMeddelande('Barnet är tillagt. Koppla en dator under Inställningar.');
      await uppdatera(false);
    });
    $('#namn').focus();
  });
}

function dialogInstallningar(id) {
  const b = data.barn.find(x => x.id === id);
  if (!b) return;
  const datorer = data.datorer.filter(d => d.child_id === id);
  oppnaDialog(`
    <h2>${esc(b.name)}</h2>
    <form id="installningar">
      <label for="namn">Namn</label>
      <input id="namn" maxlength="40" required value="${esc(b.name)}">
      ${stegare('vardag', 'Vardagar (mån–fre)', b.weekday_minutes)}
      ${stegare('helg', 'Helger (lör–sön)', b.weekend_minutes)}
      <button type="submit" class="primar bred" style="margin-top:8px">Spara</button>
    </form>

    <h2 style="margin-top:26px">Datorer</h2>
    <ul class="datorer" style="font-size:16px">
      ${datorer.map(d => `<li><span style="flex:1">${esc(d.name)}</span><button class="lank" data-tabort-dator="${d.id}">Ta bort</button></li>`).join('') || '<li>Inga datorer kopplade.</li>'}
    </ul>
    <div id="kodruta"></div>
    <button class="bred" id="koppla" style="margin-top:10px">Koppla en dator</button>

    <div class="knapprad tva" style="margin-top:26px">
      <button class="lank" id="tabortBarn">Ta bort barnet</button>
      <button id="stang">Stäng</button>
    </div>`, () => {
    const rot = $('#dialogInnehall');
    kopplaStegare(rot);
    $('#stang').addEventListener('click', stangDialog);
    $('#installningar').addEventListener('submit', async e => {
      e.preventDefault();
      const { error } = await db.from('children').update({
        name: $('#namn').value.trim(),
        weekday_minutes: Number($('#vardag').dataset.varde),
        weekend_minutes: Number($('#helg').dataset.varde),
      }).eq('id', id);
      if (error) { visaMeddelande(felText(error)); return; }
      stangDialog();
      visaMeddelande('Sparat.');
      await uppdatera(false);
    });
    $('#koppla').addEventListener('click', async () => {
      const { data: svar, error } = await db.rpc('create_pairing_code', { p_child: id });
      if (error) { visaMeddelande(felText(error)); return; }
      $('#kodruta').innerHTML = `
        <div class="kort" style="margin:12px 0 0">
          <p class="info" style="margin-top:0">Kör installationen på ${esc(b.name)}s dator (installera.cmd som administratör) och skriv in koden när den frågar. Koden gäller till ${klockslag(svar.expires_at)}.</p>
          <div class="kod">${esc(svar.code)}</div>
        </div>`;
      $('#kodruta').scrollIntoView({ behavior: 'smooth', block: 'center' });
    });
    rot.querySelectorAll('[data-tabort-dator]').forEach(k => k.addEventListener('click', async () => {
      if (!confirm('Ta bort datorn? Den slutar då att hämta nya regler.')) return;
      const { error } = await db.from('devices').delete().eq('id', k.dataset.tabortDator);
      if (error) { visaMeddelande(felText(error)); return; }
      stangDialog();
      await uppdatera(false);
    }));
    $('#tabortBarn').addEventListener('click', async () => {
      if (!confirm(`Ta bort ${b.name} och all sparad tid?`)) return;
      const { error } = await db.from('children').delete().eq('id', id);
      if (error) { visaMeddelande(felText(error)); return; }
      stangDialog();
      await uppdatera(false);
    });
  });
}

// ---------------------------------------------------------------- Start

$('#loggaUt').addEventListener('click', async () => { await db.auth.signOut(); });

db.auth.onAuthStateChange((handelse, ny) => {
  session = ny;
  if (handelse === 'PASSWORD_RECOVERY') { setTimeout(dialogNyttLosenord, 0); }
  if (session) { vy.innerHTML = '<p class="laddar">Laddar …</p>'; setTimeout(() => uppdatera(false), 0); }
  else { data = { barn: [], datorer: [], anvandning: [], andringar: [] }; harData = false; visaInloggning(); }
});

function dialogNyttLosenord() {
  oppnaDialog(`
    <h2>Välj nytt lösenord</h2>
    <form id="nyttLosen">
      <label for="losen1">Nytt lösenord</label>
      <input id="losen1" type="password" minlength="6" autocomplete="new-password" required>
      <button type="submit" class="primar bred" style="margin-top:16px">Spara</button>
    </form>`, () => {
    $('#nyttLosen').addEventListener('submit', async e => {
      e.preventDefault();
      const { error } = await db.auth.updateUser({ password: $('#losen1').value });
      if (error) { visaMeddelande(felText(error)); return; }
      stangDialog();
      visaMeddelande('Lösenordet är bytt.');
    });
  });
}

function starta() {
  clearInterval(timer);
  timer = setInterval(() => { if (!document.hidden && !dialogOppen()) uppdatera(); }, UPPDATERA_MS);
}
document.addEventListener('visibilitychange', () => { if (!document.hidden) uppdatera(); });
starta();

if ('serviceWorker' in navigator) {
  navigator.serviceWorker.register('sw.js').catch(() => {});
}
