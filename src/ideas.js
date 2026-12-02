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
  return ({ Text:'note', FreeText:'note', Highlight:'highlight', Underline:'underline', Ink:'ink',
    StrikeOut:'other', Squiggly:'other', Square:'other' })[type] || type;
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
  return ideas.filter(idea => {
    if (type !== 'all' && ideaKind(idea.type) !== type) return false;
    if (page !== null && idea.page !== page) return false;
    if (tag && !(idea.tags || []).some(value => normalize(value) === normalize(tag))) return false;
    const text = normalize([idea.comment, idea.text, ...(idea.tags || [])].filter(Boolean).join(' '));
    return words.every(word => text.includes(word));
  }).sort((a, b) => sort === 'newest'
    ? (b.created || 0) - (a.created || 0) || a.page - b.page
    : a.page - b.page || (a.created || 0) - (b.created || 0));
}

// Store only the changed annotation, so long ink strokes are not copied into
// a full-document snapshot for every note or tag edit.
export function applyIdeaChange(marks, change, undo = false) {
  const target = undo ? change.before : change.after;
  const id = (change.before || change.after).id;
  const result = marks.filter(mark => mark.id !== id);
  if (target) result.splice(Math.min(change.index, result.length), 0, target);
  return result;
}
