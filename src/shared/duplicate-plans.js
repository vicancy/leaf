const key=value=>String(value??'').replaceAll('/','\\').toLowerCase();
const folderKey=value=>key(value).replace(/\\+$/,'');
export const isUnderFolder=(folder,root)=>folderKey(folder)===folderKey(root)||folderKey(folder).startsWith(folderKey(root)+'\\');
const nameLength=name=>Array.from(name.normalize('NFC').replace(/\.pdf$/i,'')).length;
export const shortestName=(files,kept)=>files.reduce((best,file)=>nameLength(file.name)<nameLength(best)?file.name:best,kept.name);
export const hasReadingData=file=>!!file.reading?.protected;
export const matchesLibrary=(group,root)=>!!root&&group.files.some(file=>isUnderFolder(file.folder,root));

// Match exact folder combinations. Only the user's library shortcut includes
// descendants; inferring a common ancestor could mix unrelated collections.
export function duplicateBatches(groups,root='',overrides=new Map()){
  const batches=new Map();
  for(const group of groups){
    if(overrides.has(group.id)||matchesLibrary(group,root)||group.files.filter(hasReadingData).length>1)continue;
    const folders=new Map(group.files.map(file=>[folderKey(file.folder),file.folder]));
    const keys=[...folders.keys()].sort(),id=JSON.stringify(keys);
    if(!batches.has(id))batches.set(id,{id,folders:keys.map(key=>folders.get(key)),groups:[]});
    batches.get(id).groups.push(group);
  }
  return [...batches.values()].sort((a,b)=>b.groups.length-a.groups.length||a.id.localeCompare(b.id));
}
export function duplicatePlan(group,rules={},override){
  if(override)return {...override,custom:true};
  const protectedCopies=group.files.filter(hasReadingData);
  if(protectedCopies.length>1)return {selected:[],reason:'reading'};
  let candidates=rules.folder?group.files.filter(f=>isUnderFolder(f.folder,rules.folder)):[];
  if(!candidates.length&&rules.batchFolder)candidates=group.files.filter(f=>folderKey(f.folder)===folderKey(rules.batchFolder));
  if(!candidates.length)return {selected:[],reason:'location'};
  let keep=protectedCopies[0]??candidates[0];
  if(!protectedCopies.length&&rules.names!=='keep')keep=candidates.find(f=>f.name===shortestName(candidates,keep))??keep;
  const namesDiffer=new Set(group.files.map(f=>f.name)).size>1;
  if(rules.names==='manual'&&namesDiffer)return {selected:[],keepId:keep.id,finalName:keep.name,reason:'name'};
  const finalName=rules.names==='keep'?keep.name:shortestName(group.files,keep);
  if(group.files.some(f=>f.id!==keep.id&&key(f.folder)===key(keep.folder)&&key(f.name)===key(finalName)))
    return {selected:[],keepId:keep.id,finalName:keep.name,reason:'name-conflict'};
  return {keepId:keep.id,finalName,selected:group.files.filter(f=>f.id!==keep.id).map(f=>f.id),readingPriority:!candidates.includes(keep)};
}
export function duplicateSummary(groups,rules,overrides,batchChoices=new Map()){
  const batches=duplicateBatches(groups,rules.folder,overrides),batchFolders=new Map();
  for(const batch of batches){
    batch.folder=batch.folders.find(folder=>folderKey(folder)===folderKey(batchChoices.get(batch.id)))??'';
    for(const group of batch.groups)batchFolders.set(group.id,batch.folder);
  }
  const plans=groups.map(group=>({group,plan:duplicatePlan(group,{...rules,batchFolder:batchFolders.get(group.id)},overrides.get(group.id))}));
  const byGroup=new Map(plans.map(({group,plan})=>[group.id,plan]));
  for(const batch of batches){
    batch.ready=batch.groups.filter(group=>byGroup.get(group.id).selected.length).length;
    batch.readingPriority=batch.groups.filter(group=>byGroup.get(group.id).readingPriority).length;
  }
  const ready=plans.filter(({plan})=>plan.selected.length);
  const pending=plans.filter(({plan})=>plan.reason==='location').length;
  const matching=groups.filter(group=>matchesLibrary(group,rules.folder));
  return {plans,ready,batches,pending,aside:plans.length-ready.length-pending,untouched:plans.length-ready.length,
    matching:matching.length,library:matching.filter(group=>!overrides.has(group.id)&&group.files.filter(hasReadingData).length<=1).length,
    count:ready.reduce((n,{plan})=>n+plan.selected.length,0),bytes:ready.reduce((n,{group,plan})=>n+group.files.filter(f=>plan.selected.includes(f.id)).reduce((sum,f)=>sum+f.size,0),0)};
}
