// Loaded before the page is drawn: a chosen theme would flash in the other one first.
'use strict';

const savedTheme = () => { try { return localStorage.getItem('theme') || 'system'; } catch { return 'system'; } };
// A theme that is not there matches no rule: the system's choice stays.
const showTheme = id => {
  if (id === 'system') delete document.documentElement.dataset.theme;
  else document.documentElement.dataset.theme = id;
};
showTheme(savedTheme());
