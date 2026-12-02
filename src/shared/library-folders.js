// Start near the PDFs: include two parents, merge overlapping groups, and omit
// filesystem roots unless PDFs actually live there. Compact unbranched folders
// only when their PDFs all belong to the child.
export function buildFolderTree(folders) {
  const roots=[], nodes=new Map(), anchors=new Set();
  const filesystemRoot=path=>path==='/'||/^[A-Za-z]:\/$/.test(path)||/^\/\/[^/]+\/[^/]+$/.test(path);
  for (const {path:raw,count} of folders) {
    if (!raw || count<=0) continue;
    const normalized=raw.replaceAll('\\','/').replace(/\/+$/,'');
    let parts=normalized.split('/').filter(Boolean), path='';
    if (!parts.length) { parts=['/']; }
    else if (normalized.startsWith('//') && parts.length>=2) {
      parts=['//'+parts[0]+'/'+parts[1],...parts.slice(2)];
    } else if (normalized.startsWith('/')) parts=['/',...parts];
    let siblings=roots,parent=null;
    for (const name of parts) {
      path=path ? path.replace(/\/$/,'')+'/'+name : /^[A-Za-z]:$/.test(name)?name+'/':name;
      const key=path.toLocaleLowerCase();
      let node=nodes.get(key);
      if (!node) {
        node={name,path,count:0,children:[],parent};nodes.set(key,node);siblings.push(node);
      }
      node.count+=count;siblings=node.children;parent=node;
    }
    let anchor=parent;
    for(let level=0;level<2&&anchor.parent&&!filesystemRoot(anchor.parent.path);level++)anchor=anchor.parent;
    anchors.add(anchor);
  }
  const sort=nodes=>{nodes.sort((a,b)=>a.name.localeCompare(b.name,undefined,{numeric:true}));for(const node of nodes)sort(node.children);};
  sort(roots);
  const groups=[...anchors].filter(node=>{
    for(let parent=node.parent;parent;parent=parent.parent)if(anchors.has(parent))return false;
    return true;
  });
  function display(node){
    let name=node.name;const mergedPaths=[node.path];
    while(node.children.length===1&&node.count===node.children[0].count){
      node=node.children[0];name+='/'+node.name;mergedPaths.push(node.path);
    }
    return {name,path:node.path,mergedPaths,count:node.count,children:node.children.map(display)};
  }
  const result=groups.map(display).sort((a,b)=>a.name.localeCompare(b.name,undefined,{numeric:true}));
  for(const node of result)if(result.filter(other=>other.name===node.name).length>1)node.name=node.path;
  return result;
}

export function folderExpanded(path,depth,state) {
  return depth===0 ? !state.closedFolders.includes(path.replace(/\/$/,'')) : state.expandedFolders.includes(path);
}
