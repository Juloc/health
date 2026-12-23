// "n übernehmen": the button says how many values the ticked kinds would bring. Without script it says "Übernehmen".
const BOXES = 'input[type=checkbox][name=kind]';

function count() {
  const card = document.querySelector('[data-import-counts]');
  if (!card) return;
  const counts = new Map(card.dataset.importCounts.split(',').map((pair) => { const [kind, n] = pair.split(':'); return [kind, Number(n)]; }));
  let sum = 0;
  for (const box of card.querySelectorAll(BOXES)) if (box.checked) sum += counts.get(box.value) || 0;
  const words = card.dataset.importLabel.replace('{n}', sum.toLocaleString(document.documentElement.lang));
  for (const label of document.querySelectorAll('button[form="take"][value="take"] :is(.act-label, .grow)')) label.textContent = words;
}

document.addEventListener('change', (e) => { if (e.target.matches?.(BOXES)) count(); });
document.addEventListener('base:page-new', () => setTimeout(count));
count();
