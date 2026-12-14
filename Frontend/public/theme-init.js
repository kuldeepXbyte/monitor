// Applies the saved theme before first paint to avoid a flash. Kept as a file (not inline) so the CSP can forbid inline scripts.
try {
  var t = (JSON.parse(localStorage.getItem('nexguard-theme') || '{}').state || {}).theme || 'dark'
  var dark = t === 'dark' || (t === 'system' && matchMedia('(prefers-color-scheme: dark)').matches)
  document.documentElement.classList.toggle('dark', dark)
} catch (e) {}
