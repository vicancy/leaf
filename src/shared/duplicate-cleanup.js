import {escapeHtml as esc} from './icons.js';
import {duplicateSummary,hasReadingData} from './duplicate-plans.js';

const size=bytes=>bytes<1048576?`${(bytes/1024).toFixed(0)} KB`:bytes<1073741824?`${(bytes/1048576).toFixed(1)} MB`:`${(bytes/1073741824).toFixed(2)} GB`;
const finalPath=(file,name)=>file.folder.replace(/[\\/]$/,'')+'\\'+name;
const reading=file=>[file.reading?.notes?`${file.reading.notes} saved notes`:'',file.reading?.bookmarks?`${file.reading.bookmarks} bookmarks`:'',file.reading?.draft?'Saved annotation draft':'',file.reading?.metadata?'Saved reading progress or library details':''].filter(Boolean).join(' · ');
const reason=plan=>({location:'Choose a location for this batch, or adjust this group.',reading:'Multiple copies have saved reading data. Keep them for now.',name:'Choose a filename, or use a bulk naming rule.','name-conflict':'The shorter name already exists in the kept folder. Choose another name.',manual:'Kept aside by you.'}[plan.reason]??(plan.readingPriority?'Kept in its original location because it has saved reading data.':''));

export async function openDuplicateCleanup(service,createPanel,shareCopies){
  const view=createPanel('Find duplicates');if(!view)return;
  const {dialog,content,error}=view,close=dialog.querySelector('[data-close]');
  let busy=false,stopping=false,scan=null,review=null,mode='scan',page=0,batchPage=0,batchFilter=new Set(),draft=null,editing=null,filter='all';
  const rules={folder:'',names:'shorter'},overrides=new Map(),batchChoices=new Map(),pageSize=20,batchPageSize=5;
  const summary=()=>duplicateSummary(scan.groups,rules,overrides,batchChoices);
  const showError=cause=>{error.textContent=cause.message;error.hidden=false;};
  const progress=message=>{const el=content.querySelector('[data-progress]');if(el)el.textContent=message;};
  service.onProgress=value=>progress(`${value.stage} · ${value.completed.toLocaleString()} of ${value.total.toLocaleString()}`);
  async function stop(){if(stopping)return;stopping=true;close.disabled=true;progress('Stopping after the current file…');try{await service.cancel();}catch(cause){showError(cause);stopping=false;close.disabled=false;}}
  close.onclick=()=>busy?stop():dialog.close();dialog.oncancel=event=>{if(busy){event.preventDefault();stop();}};
  const remove=dialog.onclose;dialog.onclose=()=>{service.onProgress=null;remove();};
  function issues(values=[]){return values.length?`<details class="maintenance-issues"><summary>${values.length} files skipped or failed</summary>${values.map(issue=>`<p><strong>${esc(issue.path)}</strong><br>${esc(issue.reason)}</p>`).join('')}</details>`:'';}
  function locations(s){
    if(!s.batches.length)return '';
    batchPage=Math.min(batchPage,Math.max(0,Math.ceil(s.batches.length/batchPageSize)-1));
    return `<section class="cleanup-locations"><h3 tabindex="-1">Choose by location</h3><p>${s.pending} groups need a location. Each choice applies only to the groups in that batch. Unchosen groups stay untouched.</p><div class="cleanup-batches">${s.batches.slice(batchPage*batchPageSize,(batchPage+1)*batchPageSize).map(batch=>`<section class="cleanup-batch" data-batch="${esc(batch.id)}"><div class="maintenance-heading"><h3>${batch.groups.length} groups · ${batch.folder?`${batch.ready} ready`:'Choose a location'}</h3><button class="quiet-button" data-batch-list>View groups</button></div><p>${batch.folders.length===1?'Copies share this folder. Keep one copy per group:':'Keep one copy per group in:'}</p><div class="cleanup-location-options">${batch.folders.map((folder,index)=>`<button class="quiet-button cleanup-location" data-batch-pick="${index}" aria-pressed="${folder===batch.folder}"><span>${folder===batch.folder?'Selected location':'Keep in'}</span><strong class="cleanup-path">${esc(folder)}</strong></button>`).join('')}</div>${batch.readingPriority?`<p class="maintenance-hint">${batch.readingPriority} groups keep a copy elsewhere to protect saved reading data.</p>`:''}${batch.folder?`<div class="cleanup-batch-status"><span>${batch.groups.length-batch.ready} groups kept aside</span><button class="quiet-button" data-batch-clear>Clear choice</button></div>`:''}</section>`).join('')}</div>${s.batches.length>batchPageSize?`<div class="maintenance-pagination"><button class="quiet-button" data-batch-page="-1" ${batchPage?'':'disabled'}>Previous batches</button><span>Batches ${batchPage*batchPageSize+1}–${Math.min(s.batches.length,(batchPage+1)*batchPageSize)} of ${s.batches.length}</span><button class="quiet-button" data-batch-page="1" ${(batchPage+1)*batchPageSize>=s.batches.length?'disabled':''}>Next batches</button></div>`:''}</section>`;
  }
  function results(){
    mode='results';review=null;const s=summary(),different=scan.groups.filter(g=>new Set(g.files.map(f=>f.name)).size>1).length;
    const nameChoices=s.plans.filter(({plan})=>plan.reason==='name'||plan.reason==='name-conflict').length;
    const protectedGroups=s.plans.filter(({plan})=>plan.reason==='reading').length;
    content.innerHTML=`<div class="cleanup-heading"><h3>${scan.groups.length?`${s.ready.length} groups ready. ${s.pending} need a location. ${s.aside} kept aside.`:'No identical copies found.'}</h3><p>${scan.groups.length} groups of identical PDFs · different contents stay separate.</p></div>
      ${scan.groups.length?`<section class="cleanup-rules"><h3>Cleanup preferences</h3><div class="cleanup-fields"><div class="cleanup-folder"><span class="cleanup-field-label">Library shortcut · optional</span><span class="cleanup-path" data-preferred-root>${rules.folder?esc(rules.folder):'No library folder chosen'}</span><div class="cleanup-folder-actions"><button class="quiet-button" data-pick-folder>${rules.folder?'Change folder…':'Choose library folder…'}</button>${rules.folder?'<button class="quiet-button" data-clear-folder>Clear library shortcut</button>':''}</div><span class="maintenance-hint">${rules.folder?(s.matching?`${s.matching} of ${scan.groups.length} groups have copies here. Shortcut applies to ${s.library} groups; custom choices and groups with reading data on multiple copies are excluded.`:'No duplicate copies found here. Choose locations below; unchosen groups stay untouched.'):'Choose a library root to handle matching groups together.'}</span></div><label>When filenames differ<select data-names aria-label="Filename rule"><option value="shorter" ${rules.names==='shorter'?'selected':''}>Prefer the shorter filename</option><option value="keep" ${rules.names==='keep'?'selected':''}>Use the kept copy’s filename</option><option value="manual" ${rules.names==='manual'?'selected':''}>Let me choose the name</option></select></label></div><p class="maintenance-hint">The shortcut prefers existing copies in this folder and all its subfolders. Other groups use their batch choices. Reading data takes priority. Your custom choices stay unchanged.${rules.names==='shorter'?' Names are chosen from existing files; equal lengths keep the retained copy’s name.':''}</p></section>
      ${locations(s)}<div class="cleanup-summary"><div><strong>${s.ready.length} ready groups</strong><span>Keep one copy and recycle the extras.</span><button class="quiet-button" data-list="ready" ${s.ready.length?'':'disabled'}>View suggestions</button></div><div><strong>${different} groups with different names</strong><span>${nameChoices?`${nameChoices} need a name choice.`:'Filename rules apply after choosing a location.'}</span><button class="quiet-button" data-list="names" ${different?'':'disabled'}>Review names</button></div><div><strong>${s.aside} groups kept aside</strong><span>${protectedGroups} have reading data on multiple copies.</span><button class="quiet-button" data-list="aside" ${s.aside?'':'disabled'}>View kept-aside groups</button></div></div>
      <button class="quiet-button" data-list="all">View all ${scan.groups.length} groups</button>`:''}
      ${service.sharedCopies?'<section class="maintenance-section"><h3>Keep the files, share the reading record</h3><p>Show one book in Leaf with shared progress, tags, bookmarks and annotations. All PDF copies stay in place.</p><button class="quiet-button" data-share>Share reading records…</button></section>':''}${issues(scan.skipped)}<div class="cleanup-footer"><div role="status">${s.count} copies selected for recycling · ${size(s.bytes)}<small>${s.untouched} groups kept untouched</small></div><div class="dialog-actions"><button class="quiet-button" data-scan>Compare again</button><button class="primary-button" data-review ${s.count?'':'disabled'}>Review ${s.count} copies</button></div></div>`;
  }
  function list(){
    mode='list';const s=summary();let items=s.plans;
    if(filter==='ready')items=items.filter(({plan})=>plan.selected.length);
    if(filter==='aside')items=items.filter(({plan})=>!plan.selected.length&&plan.reason!=='location');
    if(filter==='names')items=items.filter(({group})=>new Set(group.files.map(f=>f.name)).size>1);
    if(filter==='batch')items=items.filter(({group})=>batchFilter.has(group.id));
    page=Math.min(page,Math.max(0,Math.ceil(items.length/pageSize)-1));
    content.innerHTML=`<button class="quiet-button" data-results>Back to summary</button><p>${items.length} groups · custom choices are preserved when bulk rules change.</p><div class="duplicate-groups">${items.slice(page*pageSize,(page+1)*pageSize).map(({group,plan})=>{
      const keep=group.files.find(f=>f.id===plan.keepId);return `<section class="duplicate-group"><div class="maintenance-heading"><h3>${esc(keep?.name??group.files[0].name)}</h3><button class="quiet-button" data-edit="${esc(group.id)}">Adjust group</button></div><p>${group.files.length} copies · ${plan.selected.length?`${plan.selected.length} to recycle`:'All copies kept'}${plan.custom?' · Your choice':''}</p>${keep&&plan.selected.length?`<p class="cleanup-path">Final file: ${esc(finalPath(keep,plan.finalName))}</p>`:''}${reason(plan)?`<p>${esc(reason(plan))}</p>`:''}${group.files.map(file=>`<p class="cleanup-path"><strong>${plan.selected.includes(file.id)?'Recycle':'Keep'}</strong> · ${esc(file.path)}${reading(file)?`<br><span class="maintenance-hint">${esc(reading(file))}</span>`:''}</p>`).join('')}</section>`;
    }).join('')}</div>${items.length>pageSize?`<div class="maintenance-pagination"><button class="quiet-button" data-page="-1" ${page?'':'disabled'}>Previous</button><span>Groups ${page*pageSize+1}–${Math.min(items.length,(page+1)*pageSize)} of ${items.length}</span><button class="quiet-button" data-page="1" ${(page+1)*pageSize>=items.length?'disabled':''}>Next</button></div>`:''}`;
  }
  function edit(groupId){
    const item=summary().plans.find(({group})=>group.id===groupId);editing=item.group;const p=item.plan;
    const keep=editing.files.find(f=>f.id===p.keepId)??editing.files.find(hasReadingData)??editing.files[0];
    draft={keepId:keep.id,finalName:p.finalName??keep.name,selected:[...p.selected]};editor();
  }
  function editor(){
    mode='edit';const keep=editing.files.find(f=>f.id===draft.keepId);
    const source=editing.files.find(f=>f.name===draft.finalName)?.id??'custom';
    content.innerHTML=`<button class="quiet-button" data-list="${filter}">Back to groups</button><p>Choose the retained copy and its filename independently. Reading data stays with its original copy.</p><h3>Which copies stay?</h3><div class="cleanup-copies">${editing.files.map(file=>`<section class="duplicate-group"><label class="cleanup-radio"><input type="radio" name="cleanup-keeper" value="${esc(file.id)}" ${file.id===draft.keepId?'checked':''} data-keeper> Keep this copy as the main file</label><p><strong>${esc(file.name)}</strong></p><p class="cleanup-path">${esc(file.path)}</p><p class="maintenance-hint">${esc(file.description.split('\n').slice(2).join(' · '))}${reading(file)?`<br>${esc(reading(file))}`:''}</p><label class="cleanup-radio"><input type="checkbox" data-recycle-copy value="${esc(file.id)}" ${draft.selected.includes(file.id)?'checked':''} ${file.id===draft.keepId||hasReadingData(file)?'disabled':''}> Recycle this extra copy</label>${hasReadingData(file)?'<p class="maintenance-hint">Kept because it has saved reading data.</p>':''}</section>`).join('')}</div>
      <div class="cleanup-fields"><label>Filename source<select data-name-source>${editing.files.map(file=>`<option value="${esc(file.id)}" ${file.id===source?'selected':''}>${esc(file.name)}</option>`).join('')}<option value="custom" ${source==='custom'?'selected':''}>Enter another name</option></select></label><label>Final filename<input data-final-name value="${esc(draft.finalName)}" spellcheck="false"></label></div><p class="cleanup-path" data-final-path>Final file: ${esc(finalPath(keep,draft.finalName))}</p><div class="dialog-actions"><button class="quiet-button" data-keep-all>Keep all copies</button><button class="primary-button" data-save>Use this plan</button></div>`;
  }
  function confirmation(){
    mode='review';const renamed=review.plans.filter(p=>p.finalPath&&p.finalPath!==p.keep.path);
    content.innerHTML=`<h3>Review cleanup</h3><p>Move ${review.count} files (${size(review.bytes)}) to the Windows Recycle Bin? ${renamed.length} retained files will be renamed.</p><p>Deletion in a synced folder also syncs to your other devices. Saved reading data is not merged.</p><div class="duplicate-groups">${review.plans.map(plan=>`<section class="duplicate-group"><h3>Keep</h3>${(plan.retained??[plan.keep]).map(file=>`<p class="cleanup-path">${esc(file.id===plan.keep.id?(plan.finalPath??file.path):file.path)}${file.id===plan.keep.id&&plan.finalPath&&plan.finalPath!==file.path?`<br><span class="maintenance-hint">Rename from ${esc(file.path)}</span>`:''}</p>`).join('')}<h3>Recycle</h3>${plan.selected.map(file=>`<p class="cleanup-path">${esc(file.path)}</p>`).join('')}</section>`).join('')}</div><div class="cleanup-footer"><span>${summary().untouched} groups stay untouched.</span><div class="dialog-actions"><button class="quiet-button" data-results>Back</button><button class="primary-button" data-execute>Move to Recycle Bin</button></div></div>`;
  }
  function render(){if(!scan){content.innerHTML=`<p>${mode==='done'?'Cleanup could not finish reporting. Some files may already have changed. Compare again to check the current files.':'Comparison stopped or could not finish. No files were recycled.'}</p><button class="primary-button" data-scan>Compare files</button>`;return;}if(mode==='review'&&review)confirmation();else if(mode==='edit')editor();else if(mode==='list')list();else results();}
  async function run(work,cancellable=false){
    if(busy)return;busy=true;stopping=false;error.hidden=true;close.textContent=cancellable?'Cancel':'Close';close.disabled=!cancellable;
    content.querySelectorAll('button,input,select').forEach(el=>el.disabled=true);
    try{await work();}catch(cause){render();if(!stopping)showError(cause);}finally{busy=false;stopping=false;close.disabled=false;close.textContent='Close';}
  }
  async function scanFiles(){await run(async()=>{scan=null;review=null;mode='scan';page=0;batchPage=0;overrides.clear();batchChoices.clear();content.innerHTML='<p data-progress role="status">Comparing PDFs in your library…</p>';const result=await service.scan();if(result.groups.some(g=>g.files.some(f=>!f.reading)))throw new Error('Restart Leaf to load the updated duplicate cleanup.');scan=result;results();},true);}
  content.onchange=event=>{
    const target=event.target;if(busy)return;
    if(target.matches('[data-names]')){rules.names=target.value;results();content.querySelector('[data-names]').focus();}
    if(target.matches('[data-keeper]')){const old=draft.keepId;draft.keepId=target.value;draft.selected=draft.selected.filter(id=>id!==draft.keepId);const oldFile=editing.files.find(f=>f.id===old);if(old!==draft.keepId&&!hasReadingData(oldFile)&&!draft.selected.includes(old))draft.selected.push(old);editor();content.querySelector('[data-keeper]:checked').focus();}
    if(target.matches('[data-recycle-copy]')){draft.selected=target.checked?[...draft.selected,target.value]:draft.selected.filter(id=>id!==target.value);}
    if(target.matches('[data-name-source]')){if(target.value!=='custom')draft.finalName=editing.files.find(f=>f.id===target.value).name;editor();content.querySelector('[data-final-name]').focus();}
  };
  content.oninput=event=>{if(event.target.matches('[data-final-name]')){draft.finalName=event.target.value;content.querySelector('[data-name-source]').value='custom';content.querySelector('[data-final-path]').textContent='Final file: '+finalPath(editing.files.find(f=>f.id===draft.keepId),draft.finalName);}};
  content.onclick=event=>{
    const target=event.target.closest('button');if(!target||busy)return;
    error.hidden=true;
    if(target.hasAttribute('data-share')){dialog.addEventListener('close',()=>shareCopies?.(),{once:true});dialog.close();}
    if(target.hasAttribute('data-scan'))scanFiles();
    if(target.hasAttribute('data-pick-folder'))run(async()=>{const folder=await service.pickFolder();if(folder){rules.folder=folder;batchPage=0;}results();content.querySelector('[data-pick-folder]').focus();});
    if(target.hasAttribute('data-clear-folder')){rules.folder='';batchPage=0;results();content.querySelector('[data-pick-folder]').focus();}
    if(target.hasAttribute('data-batch-pick')||target.hasAttribute('data-batch-clear')){
      const id=target.closest('[data-batch]').dataset.batch,batch=summary().batches.find(batch=>batch.id===id);
      if(target.hasAttribute('data-batch-clear'))batchChoices.delete(id);else batchChoices.set(id,batch.folders[Number(target.dataset.batchPick)]);
      results();const row=[...content.querySelectorAll('[data-batch]')].find(row=>row.dataset.batch===id);row?.querySelector(`[data-batch-pick="${target.dataset.batchPick??0}"]`)?.focus();
    }
    if(target.hasAttribute('data-batch-list')){const id=target.closest('[data-batch]').dataset.batch;batchFilter=new Set(summary().batches.find(batch=>batch.id===id).groups.map(group=>group.id));filter='batch';page=0;list();}
    if(target.hasAttribute('data-batch-page')){batchPage+=Number(target.dataset.batchPage);results();const heading=content.querySelector('.cleanup-locations h3');heading.focus({preventScroll:true});heading.scrollIntoView({block:'start'});}
    if(target.hasAttribute('data-results'))results();
    if(target.hasAttribute('data-list')){filter=target.dataset.list;page=0;list();}
    if(target.hasAttribute('data-page')){page+=Number(target.dataset.page);list();}
    if(target.hasAttribute('data-edit'))edit(target.dataset.edit);
    if(target.hasAttribute('data-keep-all')){overrides.set(editing.id,{selected:[],reason:'manual'});list();}
    if(target.hasAttribute('data-save')){
      if(!draft.finalName.trim().toLowerCase().endsWith('.pdf')||/[<>:"/\\|?*\x00-\x1f]/.test(draft.finalName)||draft.finalName!==draft.finalName.trim()||draft.finalName.length<=4){showError(new Error('Enter a valid filename ending in .pdf.'));return;}
      overrides.set(editing.id,{...draft,selected:[...draft.selected],...(!draft.selected.length?{reason:'manual'}:{})});list();
    }
    if(target.hasAttribute('data-review'))run(async()=>{review=await service.review(scan.id,summary().ready.map(({group,plan})=>({groupId:group.id,selected:plan.selected,keepId:plan.keepId,finalName:plan.finalName})));confirmation();});
    if(target.hasAttribute('data-execute'))run(async()=>{
      const id=review.id;scan=null;review=null;mode='done';content.innerHTML='<p data-progress role="status">Applying the reviewed cleanup…</p>';
      const result=await service.recycle(id);content.innerHTML=`<p role="status">${result.recycled.length} files moved to the Recycle Bin. ${result.renamed?.length??0} retained files renamed.${result.cancelled?' Stopped; remaining files were kept.':''}</p>${(result.renamed??[]).map(r=>`<p class="cleanup-path">Renamed: ${esc(r.from)} → ${esc(r.to)}</p>`).join('')}<p>Restore a file from the Recycle Bin, then open it in Leaf to bring it back to your library.</p>${issues(result.failed)}<button class="primary-button" data-scan>Compare again</button>`;
    },true);
  };
  await scanFiles();
}
