const hex=bytes=>Array.from(new Uint8Array(bytes),b=>b.toString(16).padStart(2,'0')).join('').toUpperCase();

export async function importBookmarkSnapshot(bridge,namespace,legacyId,rawJson,dryRun=false,entity='bookmarks'){
  const bytes=new TextEncoder().encode(rawJson);
  if(bytes.length>4*1024*1024)throw new Error('This import exceeds 4 MiB. The original browser bookmarks are retained.');
  const {uploadId}=await bridge.call('migration.upload.begin',{namespace,legacyId,byteLength:bytes.length,sha256:hex(await crypto.subtle.digest('SHA-256',bytes))});
  try{
    for(let offset=0;offset<bytes.length;offset+=65536){const part=bytes.subarray(offset,offset+65536);let binary='';for(const byte of part)binary+=String.fromCharCode(byte);await bridge.call('migration.upload.chunk',{uploadId,offset,data:btoa(binary)});}
    return await bridge.call('migration.upload.finish',{uploadId,dryRun,entity});
  }catch(error){await bridge.call('migration.upload.cancel',{}).catch(()=>{});throw error;}
}

export async function readImportRaw(bridge,item){
  let raw='',offset=0;
  do{const part=await bridge.call('migration.raw',{namespace:item.namespace,legacyId:item.legacyId,offset});if(part.nextOffset<offset||part.nextOffset===offset&&part.rawLength!==offset)throw new Error('Import content did not advance.');raw+=part.rawJson;offset=part.nextOffset;if(offset===part.rawLength)return raw;}while(true);
}

export async function showLibraryImportReview(commands){
  const dialog=document.createElement('dialog'),heading=document.createElement('h2'),content=document.createElement('div'),status=document.createElement('p'),close=document.createElement('button'),actions=document.createElement('div'),opener=document.activeElement;dialog.className='import-review-dialog';dialog.setAttribute('aria-label','Library imports');actions.className='dialog-actions';
  heading.textContent='Library imports';close.textContent='Done';close.className='quiet-button';close.onclick=()=>dialog.close();dialog.onclose=()=>{dialog.remove();if(opener?.isConnected)opener.focus();};actions.append(close);dialog.append(heading,status,content,actions);document.body.append(dialog);dialog.showModal();
  async function load(offset=0){try{const rows=await commands.bridge.call('migration.review',{offset});if(!offset)content.replaceChildren();appendImportItems(content,rows,commands.bridge,()=>load(),commands);status.textContent=rows.length?'Original data is retained. Review each item before applying.':'No more imports need review.';if(rows.length){const more=document.createElement('button');more.textContent='Load more';more.className='quiet-button';more.onclick=()=>{more.remove();load(offset+rows.length);};content.append(more);}}catch(error){status.textContent=error.message;}}
  await load();
}

function element(tag,text,className){const node=document.createElement(tag);node.textContent=text;if(className)node.className=className;return node;}
function comparison(rows){
  const table=document.createElement('table');table.className='import-comparison';
  const head=document.createElement('thead'),heading=document.createElement('tr');
  for(const label of ['Field','Current','Imported']){const cell=element('th',label);cell.scope='col';heading.append(cell);}head.append(heading);table.append(head);
  const body=document.createElement('tbody');
  for(const [label,current,imported] of rows){const row=document.createElement('tr'),name=element('th',label);name.scope='row';row.append(name,element('td',current),element('td',imported));body.append(row);}table.append(body);return table;
}
function metadataReview(details,item,bridge,commands,onChange,status,summary,actions){
  const content=document.createElement('div');content.className='import-preview';details.insertBefore(content,actions);
  const compare=element('button','Compare changes','quiet-button');actions.append(compare);
  let retained;
  try{retained=JSON.parse(item.rawJson);summary.textContent=retained.kind==='tag'||retained.kind==='shelf'?`Restore ${retained.kind}: ${retained.name}`:retained.title?`Review document: ${retained.title}`:'Review reading position';}catch{summary.textContent='Review library import';}
  compare.onclick=async()=>{
    compare.disabled=true;content.replaceChildren();
    try{
      const imported=item.rawLength>item.rawJson.length?JSON.parse(await readImportRaw(bridge,item)):retained;
      if(!imported)throw new Error('The saved data could not be read. Export the original data for review.');
      let current,name=null,applyLabel,keepLabel='Keep current values';
      if(item.namespace==='library-metadata'){
        if(['tag','shelf'].includes(imported.kind)){
          summary.textContent=`Restore ${imported.kind}: ${imported.name}`;
          content.append(element('p',`A ${imported.kind} with this name already exists. Restore this ${imported.kind} under a different name; the existing ${imported.kind} stays unchanged.`));
          content.append(element('p',`Restore links to ${imported.members.length} document${imported.members.length===1?'':'s'}.`));
          const label=element('label',`New ${imported.kind} name`,'import-name');name=document.createElement('input');name.required=true;name.value=imported.name;label.append(name);content.append(label);
          applyLabel=`Restore ${imported.kind}`;keepLabel='Keep current library';
        }else{
          summary.textContent='Review reading position';
          content.append(element('p',`Imported position: page ${imported.page??'unknown'}. Open the PDF and check this page before setting your reading position. This import cannot verify the original page.`));
          keepLabel='Keep current reading position';
        }
      }else if(item.documentId&&item.status==='conflict'){
        current=await bridge.call('document.metadata',{documentId:item.documentId});
        summary.textContent=`Review document: ${current.title||imported.title}`;
        const statusName=value=>({reading:'In progress',finished:'Finished',unread:'Unread'}[value]||value);
        content.append(comparison([
          ['Title',current.title,imported.title],
          ['Favorite',current.favorite?'Yes':'No',imported.favorite?'Yes':'No'],
          ['Reading status',statusName(current.status),imported.finished?'Finished':imported.lastOpened>0?'In progress':'Unread'],
        ]));
        for(const [key,label] of [['tags','Tags to add'],['shelves','Shelves to add']])content.append(element('p',`${label}: ${imported[key]?.join(', ')||'None'}. Existing memberships are kept.`));
        content.append(element('p',`Applying replaces the title, favorite and reading status shown above. Your saved reading position is kept. Imported page ${imported.page} is used only when there is no saved position or active reading session and the page is valid.`));
        applyLabel='Apply imported values';
      }else{
        content.append(element('p','This import is not linked to a verified PDF. Link the original source to the correct document before applying it, or keep the current library.'));
        keepLabel='Keep current library';
      }
      const choices=element('div','','import-review-actions');content.append(choices);
      for(const [action,label] of [['keep-current',keepLabel],...(applyLabel?[['use-imported',applyLabel]]:[])]){
        const button=element('button',label,'quiet-button');choices.append(button);
        button.onclick=async()=>{
          if(action==='use-imported'&&name&&!name.reportValidity())return;
          const buttons=[...actions.querySelectorAll('button'),...choices.querySelectorAll('button')];buttons.forEach(b=>b.disabled=true);if(name)name.disabled=true;
          try{await commands.command('library.resolveImport',{namespace:item.namespace,legacyId:item.legacyId,action,name:name?.value||'',expectedVersion:current?.metadataVersion??0});await onChange();}
          catch(error){status.textContent=error.message;buttons.forEach(b=>b.disabled=false);if(name)name.disabled=false;if(error.code==='Conflict'){choices.remove();compare.hidden=false;compare.textContent='Compare again';}}
        };
      }
      compare.hidden=true;
    }catch(error){status.textContent=error.message;compare.disabled=false;}
  };
}

export function appendImportItems(container,rows,bridge,onChange=()=>{},commands=null){
  for(const item of rows){
    const details=document.createElement('details'),summary=document.createElement('summary'),pre=document.createElement('pre'),status=document.createElement('p'),actions=document.createElement('div');actions.className='import-review-actions';
    details.className='import-review-item';summary.textContent='Import needs review';status.textContent=item.reason||item.status;status.setAttribute('role','status');pre.textContent=item.rawJson;pre.style.cssText='white-space:pre-wrap;overflow-wrap:anywhere';
    const original=document.createElement('details');original.className='import-original';original.append(element('summary','Original data'),pre);
    details.append(summary,status,original,actions);container.append(details);
    const download=document.createElement('button');download.textContent='Export original data';download.className='quiet-button';original.append(download);download.onclick=async()=>{try{const raw=await readImportRaw(bridge,item),url=URL.createObjectURL(new Blob([raw],{type:'application/json'})),link=document.createElement('a');link.href=url;link.download='leaf-retained-import.json';link.click();setTimeout(()=>URL.revokeObjectURL(url),10000);}catch(error){status.textContent=error.message;}};
    if(item.namespace.startsWith('notes-')){const preview=document.createElement('button');preview.textContent='View retained image';preview.className='quiet-button';actions.append(preview);preview.onclick=async()=>{try{const original=JSON.parse(await readImportRaw(bridge,item));if(typeof original.screenshot!=='string'||!/^data:image\/(png|jpeg|webp);base64,/.test(original.screenshot))throw new Error('This item has no embedded image. Export its original data for review.');const image=document.createElement('img');image.alt='Retained legacy note image';image.src=original.screenshot;image.style.maxWidth='100%';details.insertBefore(image,actions);preview.remove();}catch(error){status.textContent=error.message;}};}
    if(item.rawLength>item.rawJson.length){const full=document.createElement('button');full.textContent='Load full original';full.className='quiet-button';full.onclick=async()=>{full.disabled=true;try{pre.textContent=await readImportRaw(bridge,item);full.remove();}catch(error){status.textContent=error.message;full.disabled=false;}};original.append(full);}
    if(commands&&(item.namespace==='library-metadata'||item.namespace.startsWith('metadata:'))){
      metadataReview(details,item,bridge,commands,onChange,status,summary,actions);
    }
    if(item.status==='conflict'&&item.bookmarkId){
      const compare=document.createElement('button');compare.textContent='Compare with saved bookmark';compare.className='quiet-button';actions.append(compare);
      compare.onclick=async()=>{compare.disabled=true;try{
        let current,snapshotToken,afterPage;
        do{const page=await bridge.call('bookmark.list',{documentId:item.documentId,...(snapshotToken?{snapshotToken,afterPage}:{})});current=page.items.find(x=>x.bookmarkId===item.bookmarkId);snapshotToken=page.snapshotToken;afterPage=page.nextPage;}while(!current&&afterPage!==null);
        if(!current)throw new Error('The saved bookmark was deleted. The original import remains available.');
        const saved=document.createElement('pre');saved.style.cssText=pre.style.cssText;saved.textContent=`Saved on page ${current.pageIndex+1}\n${current.title}\n${current.note}`;details.insertBefore(saved,actions);compare.remove();
        for(const [action,label]of [['keep-current','Keep saved bookmark'],['use-imported','Use imported name and note']]){
          const button=document.createElement('button');button.className='quiet-button';button.textContent=label;actions.append(button);button.onclick=async()=>{for(const b of details.querySelectorAll('button'))b.disabled=true;try{await bridge.call('migration.resolve',{namespace:item.namespace,legacyId:item.legacyId,action,bookmarkId:current.bookmarkId,expectedVersion:current.version});status.textContent='Resolved. Original import data is retained.';await onChange();}catch(error){status.textContent=error.message+' Reopen the report to compare again.';}};
        }
      }catch(error){status.textContent=error.message;compare.disabled=false;}};
    }
  }
}
