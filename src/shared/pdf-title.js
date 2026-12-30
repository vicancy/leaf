function usefulTitle(value) {
  if (typeof value !== 'string') return '';
  const title = value.replace(/\s+/g, ' ').trim().replace(/\.pdf$/i, '').trim();
  if (!title || /[\u0000-\u001f\ufffd\ufff0-\uffff]/.test(title) ||
      /^(?:untitled(?: document)?|undefined|null|\u672a\u547d\u540d|\u65e0\u6807\u9898)$/i.test(title) ||
      /^(?:[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}|[a-f0-9]{24,})$/i.test(title)) return '';
  return title;
}

// Only guess from the first page for opaque filenames. A paragraph, page
// number or footer is not a title; keep the filename if there's no heading.
async function firstHeading(pdf) {
  const page = await pdf.getPage(1);
  const { items } = await page.getTextContent();
  const [, bottom, , top] = page.view;
  const heading = items.filter(item => item.height >= 14 &&
    item.transform[5] >= top - (top - bottom) / 3 && item.str.trim())
    .sort((a, b) => b.height - a.height)[0];
  if (!heading) return '';
  const line = items.filter(item => item.str && Math.abs(item.transform[5] - heading.transform[5]) < 2)
    .map(item => item.str).join('');
  const title = usefulTitle(line);
  return title.length <= 120 && /\p{L}/u.test(title) ? title : '';
}

export async function pdfTitle(book, pdf) {
  const filename = book.filename?.replace(/\.pdf$/i, '') || '';
  // A catalog title that differs from the imported filename takes precedence.
  if (book.title && book.title !== filename) return book.title;
  if (!pdf?.getMetadata) return book.title || filename;
  try {
    const { info, metadata } = await pdf.getMetadata();
    const title = usefulTitle(metadata?.get('dc:title')) || usefulTitle(info?.Title);
    if (title) return title;
  } catch { /* Invalid optional metadata must not prevent reading. */ }
  if (!usefulTitle(filename)) {
    try { return await firstHeading(pdf) || filename; } catch { /* Scanned or unreadable page. */ }
  }
  return filename;
}
