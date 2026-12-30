const requestForm = document.getElementById('request-access');
const rolePicker = requestForm.elements.roleId;
// Keep duplicate names distinct in the picker and allow the identifier to wrap below it.
const labels = new Map();
for (const { dataset: { display } } of rolePicker.options) {
  labels.set(display, (labels.get(display) ?? 0) + 1);
}
for (const option of rolePicker.options) {
  const display = option.dataset.display;
  if (display && labels.get(display) === 1) option.label = display;
}
function showRoleName() {
  const selected = rolePicker.selectedOptions[0]?.dataset;
  document.getElementById('role-name').textContent = selected?.name ?? '';
  document.getElementById('role-purpose').textContent = selected?.purpose ?? '';
}
rolePicker.addEventListener('change', showRoleName);
window.addEventListener('pageshow', showRoleName);

const duration = requestForm.elements.durationMinutes;
function showDuration() {
  const minutes = duration.valueAsNumber;
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  document.getElementById('duration-help').textContent = duration.validity.valid && hours
    ? `${hours} ${hours === 1 ? 'hour' : 'hours'}${rest ? ` ${rest} min` : ''}`
    : '';
}
duration.addEventListener('input', showDuration);
window.addEventListener('pageshow', showDuration);

const reason = requestForm.elements.justification;
const feedback = document.getElementById('reason-feedback');
const singleLine = 'Enter a single line without tabs or line breaks.';
reason.addEventListener('beforeinput', event => {
  if (event.inputType === 'insertLineBreak' || event.inputType === 'insertParagraph') {
    event.preventDefault();
    feedback.textContent = singleLine;
  }
});
reason.addEventListener('paste', event => {
  const text = event.clipboardData?.getData('text/plain');
  if (!text) return;
  const remaining = reason.maxLength - reason.value.length + reason.selectionEnd - reason.selectionStart;
  if (text.length > remaining || /\p{Cc}/u.test(text)) {
    event.preventDefault();
    feedback.textContent = text.length > remaining
      ? 'Text not pasted. Shorten it to fit the 250-character limit.'
      : 'Text not pasted. ' + singleLine;
  }
});

function warnBeforeLeaving(event) {
  event.preventDefault();
  event.returnValue = true;
}

function updateDraft() {
  const error = /\p{Cc}/u.test(reason.value) ? singleLine : '';
  reason.setCustomValidity(error);
  feedback.textContent = error || (reason.value.length === reason.maxLength ? '250-character limit reached.' : '');
  if (rolePicker.value || reason.value || duration.value !== duration.defaultValue || duration.validity.badInput) {
    window.addEventListener('beforeunload', warnBeforeLeaving);
  } else {
    window.removeEventListener('beforeunload', warnBeforeLeaving);
  }
}
requestForm.addEventListener('input', updateDraft, { capture: true });
requestForm.addEventListener('submit', () => window.removeEventListener('beforeunload', warnBeforeLeaving));
window.addEventListener('pageshow', updateDraft);
