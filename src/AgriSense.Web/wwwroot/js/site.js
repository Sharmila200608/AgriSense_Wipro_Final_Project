document.addEventListener('DOMContentLoaded', () => {
  const io = new IntersectionObserver(es => es.forEach(e => { if (e.isIntersecting) { e.target.classList.add('show'); io.unobserve(e.target); } }), { threshold: .12 });
  document.querySelectorAll('.reveal').forEach(el => io.observe(el));
  document.querySelectorAll('[data-count]').forEach(el => {
    const t = +el.dataset.count; let n = 0; const step = Math.max(1, Math.ceil(t / 40));
    const id = setInterval(() => { n = Math.min(t, n + step); el.textContent = n; if (n >= t) clearInterval(id); }, 30);
  });
  document.querySelectorAll('input[data-filter]').forEach(i => i.addEventListener('input', () => {
    const q = i.value.toLowerCase();
    document.querySelectorAll(i.dataset.filter + ' tbody tr').forEach(r => r.style.display = r.textContent.toLowerCase().includes(q) ? '' : 'none');
  }));
  document.querySelectorAll('[data-fill]').forEach(b => b.addEventListener('click', () => { document.querySelector('input[type=email]').value = b.dataset.fill; document.querySelector('input[type=password]').focus(); }));
  document.querySelectorAll('form[data-confirm]').forEach(f => f.addEventListener('submit', e => { if (!confirm(f.dataset.confirm)) e.preventDefault(); }));
  if (window.jQuery && $.validator && $.validator.unobtrusive) { $.validator.addMethod('notfuture', v => !v || new Date(v) <= new Date()); $.validator.unobtrusive.adapters.addBool('notfuture'); }
  setTimeout(() => { if (window.bootstrap) document.querySelectorAll('.alert-dismissible').forEach(a => bootstrap.Alert.getOrCreateInstance(a).close()); }, 6000);
});
