const number = new Intl.NumberFormat('en-US');
const percent = new Intl.NumberFormat('en-US', { style: 'percent', maximumFractionDigits: 1 });
const dateTime = new Intl.DateTimeFormat('en-GB', { dateStyle: 'medium', timeStyle: 'short' });
const logTime = new Intl.DateTimeFormat('en-GB', {
  day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit', second: '2-digit',
});
const date = new Intl.DateTimeFormat('en-GB', { dateStyle: 'medium' });

export const formatNumber = (value: number) => number.format(value);
export const formatPercent = (value: number) => percent.format(value);
export const formatMs = (value: number | null) => (value === null ? '–' : `${number.format(value)} ms`);
export const formatDateTime = (iso: string) => dateTime.format(new Date(iso));
export const formatLogTime = (iso: string) => logTime.format(new Date(iso));
export const formatDate = (iso: string) => date.format(new Date(iso));
export const plural = (count: number, noun: string) => `${number.format(count)} ${noun}${count === 1 ? '' : 's'}`;
