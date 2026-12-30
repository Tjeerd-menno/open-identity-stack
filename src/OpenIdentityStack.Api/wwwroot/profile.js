const profile = document.getElementById('profile');
const profileStatus = document.getElementById('profile-status');
const fields = [...profile.querySelectorAll('input[type=text]')];
const locale = profile.elements.locale;
const languageNames = new Map([...locale.list.options].map(option => [option.value.toLowerCase(), option.label]));

function warnBeforeLeaving(event) {
  event.preventDefault();
  event.returnValue = true;
}

function updateProfile() {
  document.getElementById('language-name').textContent = languageNames.get(locale.value.toLowerCase()) ?? '';
  const dirty = profile.dataset.invalid || fields.some(field => field.value !== field.defaultValue);
  const message = dirty ? 'Unsaved profile changes' : '';
  if (profileStatus.textContent !== message) profileStatus.textContent = message;
  if (dirty) window.addEventListener('beforeunload', warnBeforeLeaving);
  else window.removeEventListener('beforeunload', warnBeforeLeaving);
}

profile.addEventListener('input', updateProfile);
profile.addEventListener('submit', () => window.removeEventListener('beforeunload', warnBeforeLeaving));
window.addEventListener('pageshow', event => {
  if (event.persisted || profile.dataset.invalid || fields.some(field => field.value !== field.defaultValue)) updateProfile();
});
