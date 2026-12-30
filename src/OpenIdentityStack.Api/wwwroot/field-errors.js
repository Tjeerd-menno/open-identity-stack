// Only clear linked field errors. Authentication and other server-wide failures stay visible.
for (const link of document.querySelectorAll('.validation-summary a[href^="#"]')) {
  const field = document.getElementById(link.hash.slice(1));
  const error = field?.closest('.form-group')?.querySelector('.validation-error');
  if (!error) continue;

  field.addEventListener('input', function clearError() {
    if (!field.validity.valid) return;
    if (field.name === 'justification' && (!field.value.trim() || /\p{Cc}/u.test(field.value))) return;
    field.removeEventListener('input', clearError);
    field.removeAttribute('aria-invalid');
    const help = field.getAttribute('aria-describedby').split(' ').filter(id => id !== error.id);
    if (help.length) field.setAttribute('aria-describedby', help.join(' '));
    else field.removeAttribute('aria-describedby');
    error.remove();
    const summary = link.closest('.validation-summary');
    link.closest('li').remove();
    if (!summary.querySelector('li')) summary.remove();
  });
}
