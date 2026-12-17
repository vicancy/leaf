import { annotationCategory } from './notes.js';

export function parseTags(value = '') {
  const values = Array.isArray(value) ? value : value.split(/[,，;；\n]/);
  const seen = new Set();
  return values.map(tag => tag.normalize('NFKC').trim().replace(/^#+/, '').trim()).filter(tag => {
    const key = tag.toLocaleLowerCase();
    if (!tag || seen.has(key)) return false;
    seen.add(key);return true;
  });
}

export function ideaKind(type) {
  return annotationCategory({type});
}

export function collectIdeas(existing, changes) {
  const edits = new Map(changes.filter(mark => mark.type === 'existing').map(mark => [mark.id, mark]));
  return existing.map(idea => {
    const edit = edits.get(idea.id);
    return edit ? { ...idea, comment: edit.comment ?? idea.comment, tags: edit.tags ?? idea.tags } : idea;
  }).concat(changes.filter(mark => mark.type !== 'existing'));
}

export function filterIdeas(ideas, { query = '', type = 'all', page = null, tag = '', sort = 'page' } = {}) {
  const normalize = value => value.normalize('NFKC').toLocaleLowerCase();
  const words = normalize(query).trim().split(/\s+/).filter(Boolean);
  const category = type === 'all' ? null : ideaKind(type);
  return ideas.filter(idea => {
    if (category !== null && annotationCategory(idea) !== category) return false;
    if (page !== null && idea.page !== page) return false;
    if (tag && !(idea.tags || []).some(value => normalize(value) === normalize(tag))) return false;
    const text = normalize([idea.comment, idea.text, ...(idea.tags || [])].filter(Boolean).join(' '));
    return words.every(word => text.includes(word));
  }).sort((a, b) => sort === 'newest'
    ? (b.created || 0) - (a.created || 0) || a.page - b.page
    : a.page - b.page || (a.created || 0) - (b.created || 0));
}
