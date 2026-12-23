// Drives the bar preview: appearance controls, clock, pinned app sets and focus timer.
const $ = id => document.getElementById(id);
const bar = $('bar'), look = $('look');

// Each theme's default corner radius, from src/Tempo.App/Themes.
const themeRadius = { glass: 14, frost: 18, midnight: 14, white: 14, black: 12 };

function applyLook() {
  bar.dataset.theme = look.theme.value;
  bar.dataset.mode = look.mode.value;
  bar.dataset.size = look.size.value;
  bar.style.setProperty('--radius', `${look.radius.value}px`);
  bar.style.setProperty('--blur', `${look.blur.value * 0.3}px`);
  $('radius-value').value = look.radius.value;
  $('blur-value').value = `${look.blur.value}%`;
  // As in Tempo: a full-width bar has square corners, and Black has no blur.
  look.radius.disabled = look.mode.value === 'full';
  look.blur.disabled = look.theme.value === 'black';
}
look.addEventListener('input', event => {
  if (event.target.name === 'theme') look.radius.value = themeRadius[event.target.value];
  applyLook();
});
look.addEventListener('submit', event => event.preventDefault());

const tile = (color, shape) => `<svg viewBox="0 0 28 28"><rect width="28" height="28" rx="7" fill="${color}"/>${shape}</svg>`;
const line = 'fill="none" stroke="#fff" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"';
const icons = {
  files: tile('#f5b82e', '<path fill="#fff" d="M6 9a2 2 0 0 1 2-2h4l2 2h6a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2z"/>'),
  web: tile('#1f8fe8', `<g ${line}><circle cx="14" cy="14" r="7.5"/><path d="M6.5 14h15M14 6.5c-5 5-5 10 0 15 5-5 5-10 0-15"/></g>`),
  mail: tile('#3f5bd9', `<path ${line} d="M7 9h14v10H7zM7 9.5l7 5.5 7-5.5"/>`),
  terminal: tile('#23262f', `<path ${line} d="m8 10 4 4-4 4M14.5 18.5H20"/>`),
  notes: tile('#12a37f', `<path ${line} d="M9 9h10M9 14h10M9 19h6"/>`),
  music: tile('#e0447c', `<g ${line}><path d="M11.5 18.5V8.5L20 7v9.5"/><circle cx="9.5" cy="18.5" r="2"/><circle cx="18" cy="16.5" r="2"/></g>`),
  photos: tile('#7a5af0', `<path ${line} d="m6.5 20 5-7 4 5 2.5-3 3.5 5z"/><circle cx="18.5" cy="9.5" r="2" fill="#fff"/>`),
  games: tile('#e8622c', `<path ${line} d="M10 11v6M7 14h6M18 12.5h.01M20.5 15.5h.01"/>`),
};
const sets = {
  Work: ['files', 'web', 'mail', 'terminal', 'notes'],
  Home: ['web', 'music', 'photos', 'games', 'files'],
};
function showSet(name) {
  $('set').textContent = name;
  $('apps').innerHTML = sets[name].map((icon, i) => `<span${i < 2 ? ' class="open"' : ''}>${icons[icon]}</span>`).join('');
}
$('set').addEventListener('click', () => showSet($('set').textContent === 'Work' ? 'Home' : 'Work'));

let endsAt = null, left = 25 * 60_000;
$('timer').addEventListener('click', () => {
  if (endsAt) { left = Math.max(0, endsAt - Date.now()); endsAt = null; }
  else { endsAt = Date.now() + (left || 25 * 60_000); }
  tick();
});

function tick() {
  const now = new Date();
  $('time').textContent = now.toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' });
  $('date').textContent = now.toLocaleDateString('en-GB', { weekday: 'short', day: 'numeric', month: 'short' }).replace(',', '');
  if (endsAt) left = Math.max(0, endsAt - now);
  if (!left) endsAt = null;
  const seconds = Math.ceil(left / 1000);
  $('timer-left').textContent = `${String(Math.floor(seconds / 60)).padStart(2, '0')}:${String(seconds % 60).padStart(2, '0')}`;
  $('timer-state').textContent = !left ? 'Done' : endsAt ? 'Focus' : left < 25 * 60_000 ? 'Paused' : 'Focus';
}

showSet('Work');
applyLook();
tick();
setInterval(tick, 1000);
