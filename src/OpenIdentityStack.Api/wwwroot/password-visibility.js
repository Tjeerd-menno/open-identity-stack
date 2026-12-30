const toggle = document.querySelector('.password-visibility');
const passwordField = document.getElementById(toggle.getAttribute('aria-controls'));
const showLabel = toggle.textContent;
function setVisible(visible) {
  passwordField.type = visible ? 'text' : 'password';
  toggle.textContent = visible ? toggle.dataset.hide : showLabel;
}
toggle.addEventListener('click', () => setVisible(passwordField.type === 'password'));
passwordField.form.addEventListener('submit', () => setVisible(false));
window.addEventListener('pagehide', () => setVisible(false));
toggle.hidden = false;
