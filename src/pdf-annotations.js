import { parseTags } from './ideas.js';

// Read all annotation metadata without rendering every page. Tags live in the
// PDF itself; ordinary readers can ignore this optional custom dictionary key.
export function readPdfIdeas(pdf, lib = globalThis.PDFLib) {
  const { PDFName, PDFDict, PDFArray, PDFNumber, PDFRawStream, decodePDFRawStream } = lib;
  const ideas = [];
  pdf.getPages().forEach((page, pageIndex) => {
    const annotations = page.node.Annots();
    if (!annotations) return;
    for (let index = 0; index < annotations.size(); index++) {
      const annotation = pdf.context.lookup(annotations.get(index));
      if (!(annotation instanceof PDFDict)) continue;
      let type = annotation.get(PDFName.of('Subtype'))?.decodeText?.();
      if (!['Text','FreeText','Highlight','Underline','Ink','StrikeOut','Squiggly','Square'].includes(type)) continue;
      const read = key => pdf.context.lookup(annotation.get(PDFName.of(key)));
      const image = read('LeafScreenshot');
      let screenshot;
      if (type === 'Square' && image instanceof PDFRawStream) {
        const bytes = decodePDFRawStream(image).decode();
        // A custom, optional PNG stream retains the excerpt without covering the page.
        if (bytes[0]===137 && bytes[1]===80 && bytes[2]===78 && bytes[3]===71) {
          let binary='';for(let i=0;i<bytes.length;i+=8192)binary+=String.fromCharCode(...bytes.subarray(i,i+8192));
          screenshot=`data:image/png;base64,${btoa(binary)}`;type='screenshot';
        }
      }
      const contents = read('Contents'), tags = read('LeafTags'), rect = read('Rect');
      const excerpt = read('LeafExcerpt')?.decodeText?.();
      const values = rect instanceof PDFArray ? rect.asArray().map(value => pdf.context.lookup(value)).filter(value => value instanceof PDFNumber).map(value => value.asNumber()) : [];
      const colors=read('C'),color=colors instanceof PDFArray&&colors.size()===3?'#'+colors.asArray().map(value=>Math.round(Math.max(0,Math.min(1,pdf.context.lookup(value).asNumber()))*255).toString(16).padStart(2,'0')).join(''):'#e3b552';
      ideas.push({ id:`pdf-${pageIndex + 1}-${index}`, page:pageIndex + 1, annotationIndex:index, type,
        comment:(excerpt!==undefined?read('LeafComment')?.decodeText?.():undefined) ?? contents?.decodeText?.() ?? '',
        ...(excerpt!==undefined?{text:excerpt}:{}), tags:tags instanceof PDFArray ? parseTags(tags.asArray().map(value => pdf.context.lookup(value)?.decodeText?.() || '')) : [],
        color,region:read('LeafRegion')?.decodeText?.()==='true',existing:true,rect:values.length === 4 ? values : null, ...(screenshot?{screenshot}:{}) });
    }
  });
  return ideas;
}

// Geometry stays in PDF coordinates so marks survive zoom, crop and page rotation.
export function rgb(hex) {
  return [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16) / 255);
}
export function bounds(points, padding = 0) {
  const xs = points.map(p => p[0]), ys = points.map(p => p[1]);
  return [Math.min(...xs) - padding, Math.min(...ys) - padding,
    Math.max(...xs) + padding, Math.max(...ys) + padding];
}
export async function exportAnnotatedPdf(source, marks, lib = globalThis.PDFLib) {
  const { PDFDocument, PDFName, PDFHexString, PDFString } = lib;
  // Never ignore encryption: re-saving an encrypted file that way can corrupt it.
  const pdf = await PDFDocument.load(source);
  const ctx = pdf.context;
  const n = value => Number(value.toFixed(4));
  for (const mark of marks) {
    const page = pdf.getPage(mark.page - 1);
    if (mark.type === 'existing') {
      const annotations = page.node.Annots();
      const annotation = annotations && ctx.lookup(annotations.get(mark.annotationIndex));
      if (!annotation?.set) throw new Error('The original annotation could not be found.');
      if (mark.comment !== undefined) {
        annotation.set(PDFName.of('Contents'), PDFHexString.fromText(mark.comment));
        if(annotation.has(PDFName.of('LeafExcerpt')))annotation.set(PDFName.of('LeafComment'),PDFHexString.fromText(mark.comment));
      }
      const tags = parseTags(mark.tags);
      if (tags.length) annotation.set(PDFName.of('LeafTags'), ctx.obj(tags.map(tag => PDFHexString.fromText(tag))));
      else annotation.delete(PDFName.of('LeafTags'));
      continue;
    }
    const color = rgb(mark.color), colorCommand = color.map(n).join(' ');
    const points = mark.type === 'screenshot' ? [[mark.rect[0],mark.rect[1]],[mark.rect[2],mark.rect[3]]] : mark.type === 'ink' ? mark.points : mark.type === 'note'
      ? [mark.point, [mark.point[0] + 20, mark.point[1] + 20]] : mark.quads.flat();
    const rect = bounds(points, mark.type === 'screenshot' ? 0 : mark.type === 'ink' ? mark.width + 1 : 1);
    const subtype = { highlight: 'Highlight', underline: 'Underline', ink: 'Ink', note: 'Text', screenshot:'Square' }[mark.type];
    const opacity = mark.type === 'highlight' ? .35 : 1;
    const dictionary = {
      Type: PDFName.of('Annot'), Subtype: PDFName.of(subtype), Rect: rect,
      C: color, CA: opacity, F: 4, P: page.ref,
      NM: PDFString.of(`leaf-${mark.id}`), T: PDFHexString.fromText('Leaf'),
      Contents: PDFHexString.fromText(mark.comment || mark.text || ''),
      M: PDFString.fromDate(new Date(mark.created || Date.now())),
    };
    const tags = parseTags(mark.tags);
    // Keep the source excerpt separate from the reader's thought for later review.
    if(mark.text){dictionary.LeafExcerpt=PDFHexString.fromText(mark.text);dictionary.LeafComment=PDFHexString.fromText(mark.comment||'');}
    if(mark.region)dictionary.LeafRegion=PDFString.of('true');
    if (tags.length) dictionary.LeafTags = ctx.obj(tags.map(tag => PDFHexString.fromText(tag)));
    let drawing = `q /GS0 gs ${colorCommand} rg ${colorCommand} RG\n`;
    if (mark.type === 'highlight' || mark.type === 'underline') {
      dictionary.QuadPoints = mark.quads.flat(2);
      for (const [tl, tr, bl, br] of mark.quads) {
        if (mark.type === 'highlight') {
          drawing += `${n(tl[0])} ${n(tl[1])} m ${n(tr[0])} ${n(tr[1])} l ${n(br[0])} ${n(br[1])} l ${n(bl[0])} ${n(bl[1])} l h f\n`;
        } else {
          drawing += `1.2 w ${n(bl[0])} ${n(bl[1])} m ${n(br[0])} ${n(br[1])} l S\n`;
        }
      }
    } else if (mark.type === 'screenshot') {
      const binary=atob(mark.screenshot.split(',')[1]);
      dictionary.LeafScreenshot=ctx.register(ctx.stream(Uint8Array.from(binary,c=>c.charCodeAt(0)),{Type:PDFName.of('EmbeddedFile'),Subtype:PDFName.of('image/png')}));
      dictionary.BS=ctx.obj({W:1,S:PDFName.of('S')});
      drawing+=`1 w ${n(rect[0]+.5)} ${n(rect[1]+.5)} ${n(Math.max(0,rect[2]-rect[0]-1))} ${n(Math.max(0,rect[3]-rect[1]-1))} re S\n`;
    } else if (mark.type === 'ink') {
      dictionary.InkList = [mark.points.flat()];
      dictionary.BS = ctx.obj({ W: mark.width, S: PDFName.of('S') });
      drawing += `${mark.width} w 1 J 1 j\n`;
      drawing += mark.points.map((p, i) => `${n(p[0])} ${n(p[1])} ${i ? 'l' : 'm'}`).join('\n') + '\nS\n';
    } else {
      dictionary.Name = PDFName.of('Comment');
      dictionary.Open = false;
      drawing += `${n(mark.point[0])} ${n(mark.point[1])} 20 20 re f\n0.35 0.32 0.18 RG 1 w\n`;
      for (const y of [6, 10, 14]) drawing += `${n(mark.point[0] + 4)} ${n(mark.point[1] + y)} m ${n(mark.point[0] + 16)} ${n(mark.point[1] + y)} l S\n`;
    }
    drawing += 'Q';
    const gs = ctx.obj({ Type: PDFName.of('ExtGState'), ca: opacity, CA: opacity,
      BM: PDFName.of(mark.type === 'highlight' ? 'Multiply' : 'Normal') });
    const appearance = ctx.flateStream(drawing, {
      Type: PDFName.of('XObject'), Subtype: PDFName.of('Form'), FormType: 1,
      BBox: rect, Resources: ctx.obj({ ExtGState: { GS0: gs } }),
    });
    dictionary.AP = ctx.obj({ N: ctx.register(appearance) });
    page.node.addAnnot(ctx.register(ctx.obj(dictionary)));
  }
  return pdf.save();
}
