const pal = ['#16a34a', '#f59e0b', '#ef4444', '#0ea5e9', '#8b5cf6', '#14b8a6', '#64748b'];
function mk(id, cfg, empty) { const c = document.getElementById(id); if (!c) return; if (empty) { c.parentElement.innerHTML = '<p class="text-muted text-center pt-5">No data yet</p>'; return; } new Chart(c, cfg); }
