import { escapeHtml as esc } from './icons.js';

// Keep each document's search independent of the sidebar's current panel.
export function createReaderSearch({getReader,getDocumentId,getRevision=()=>getReader()?.pdf,container}) {
  const documents=new Map();
  function current(){
    const id=getDocumentId(),revision=getRevision();
    if(!documents.has(id))documents.set(id,{query:'',request:0});
    const value=documents.get(id);
    if(value.revision!==revision||!value.matches)Object.assign(value,{revision,matches:[],selected:null,searched:false,pending:false,error:'',request:value.request+1});
    return value;
  }
  function update(value){
    if(current()!==value||!container.querySelector('#pdf-search-form'))return;
    const results=container.querySelector('#pdf-search-results');
    results.innerHTML=value.pending?'Searching…':value.error?esc(value.error):value.matches.length
      ?value.matches.map(page=>`<button data-search-page="${page}" ${page===value.selected?'aria-current="true"':''}>Page ${page}</button>`).join('')
      :value.searched?'No matches':'';
  }
  function render(){
    const value=current();
    container.innerHTML='<form id="pdf-search-form" class="pdf-search"><input id="pdf-query" type="search" aria-label="Find text in PDF" placeholder="Find in PDF"><button class="quiet-button">Find</button></form><div id="pdf-search-results" class="page-index" role="status"></div>';
    const input=container.querySelector('#pdf-query');input.value=value.query;
    input.oninput=()=>{value.query=input.value;};
    container.querySelector('#pdf-search-form').onsubmit=async event=>{
      event.preventDefault();
      const request=++value.request,reader=getReader(),pdf=reader.pdf,id=getDocumentId(),revision=value.revision;
      const accepted=()=>{
        if(getDocumentId()===id)current();
        return request===value.request&&revision===value.revision;
      };
      value.pending=true;value.error='';value.searched=true;update(value);
      try{
        const matches=await reader.findText(value.query);
        if(!accepted())return;
        value.matches=matches;value.selected=matches[0]??null;
        if(current()===value&&reader.pdf===pdf&&container.querySelector('#pdf-search-form')&&matches.length)await reader.reader.goTo(matches[0]);
      }catch(error){if(accepted()){value.matches=[];value.selected=null;value.error=error.message;}}
      finally{if(accepted()){value.pending=false;update(value);}}
    };
    container.querySelector('#pdf-search-results').onclick=async event=>{
      const button=event.target.closest('[data-search-page]');if(!button)return;
      const revision=value.revision;
      try{await getReader().reader.goTo(Number(button.dataset.searchPage));if(current()!==value||revision!==value.revision)return;value.selected=Number(button.dataset.searchPage);update(value);}
      catch(error){if(current()===value&&revision===value.revision){value.error=error.message;update(value);}}
    };
    update(value);input.focus();
  }
  return {render};
}
