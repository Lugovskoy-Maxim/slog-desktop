const form = document.querySelector("form");
const field = form.elements.phrase;
const hint = form.querySelector("output");
const initialHint = hint.textContent;
const en = "`qwertyuiop[]asdfghjkl;'zxcvbnm,./~QWERTYUIOP{}ASDFGHJKL:\"ZXCVBNM<>?";
const ru = "ёйцукенгшщзхъфывапролджэячсмитьбю.ЁЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭЯЧСМИТЬБЮ,";
form.hidden = false;
form.onsubmit = event => {
  event.preventDefault();
  const text = field.value;
  const russian = /[а-яё]/i.test(text);
  const english = /[a-z]/i.test(text);
  if (russian === english) {
    hint.value = russian ? "Оставьте в строке только один алфавит." : "Введите русские или английские буквы.";
    field.setAttribute("aria-invalid", "true");
    field.focus();
    return;
  }
  const [from, to] = russian ? [ru, en] : [en, ru];
  field.value = Array.from(text, char => to[from.indexOf(char)] ?? char).join("");
  field.removeAttribute("aria-invalid");
  hint.value = "Результат — " + field.value;
};
form.onreset = field.oninput = () => {
  hint.value = initialHint;
  field.removeAttribute("aria-invalid");
};
const views = document.querySelector("fieldset");
views.hidden = false;
views.onchange = event => {
  const link = document.querySelector("figure a");
  link.href = link.querySelector("img").src = event.target.value;
};
