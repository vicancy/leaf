export class NativeBridge {
  constructor({runtime=chrome.runtime,storage=localStorage}={}){this.runtime=runtime;this.storage=storage;this.pending=new Map();this.sequence=0;}
  async connect(){
    if(this.welcome)return this.welcome;if(this.connecting)return this.connecting;
    this.connecting=(async()=>{
      this.port=this.runtime.connect({name:'leaf-shared'});
      this.port.onMessage.addListener(message=>void this.receive(message));
      this.port.onDisconnect.addListener(()=>{this.port=null;this.welcome=null;for(const p of this.pending.values()){clearTimeout(p.timer);p.reject(Object.assign(new Error('Shared library disconnected. Your unsaved input is kept.'),{code:'Disconnected'}));}this.pending.clear();this.onEvent?.({event:'disconnected'});});
      const welcome=await this.send('hello',{protocolMajor:1,binaryVersion:'0.3.8',profile:'Shared',profiles:['Bookmarks','Library','NotesExport','NotesWriteback'],libraryId:this.storage.getItem('leaf-shared-library')});
      if(!((welcome.schema===6&&welcome.profile==='Bookmarks')||(welcome.schema===7&&welcome.profile==='Library')||(welcome.schema===8&&['NotesExport','NotesWriteback'].includes(welcome.profile))))throw new Error('This library requires a compatible Leaf update.');
      this.storage.setItem('leaf-shared-library',welcome.libraryId);this.welcome=welcome;return welcome;
    })();
    try{return await this.connecting;}catch(error){this.port?.disconnect();this.port=null;throw error;}finally{this.connecting=null;}
  }
  async receive(message){
    if(message.event){this.onEvent?.(message);return;}
    const pending=this.pending.get(message.id);if(!pending)return;this.pending.delete(message.id);clearTimeout(pending.timer);
    try{
      if(message.deflated){
        if(!Number.isInteger(message.length)||message.length<1||message.length>262144)throw new Error('Library response exceeds the limit.');
        const bytes=Uint8Array.from(atob(message.deflated),c=>c.charCodeAt(0)),reader=new Blob([bytes]).stream().pipeThrough(new DecompressionStream('deflate-raw')).getReader(),decoded=new Uint8Array(message.length);let length=0;
        try{while(true){const part=await reader.read();if(part.done)break;if(length+part.value.length>decoded.length)throw new Error('Expanded response exceeds the limit.');decoded.set(part.value,length);length+=part.value.length;}}finally{await reader.cancel();}
        if(length!==decoded.length)throw new Error('Invalid compressed response.');message=JSON.parse(new TextDecoder().decode(decoded));
      }
      if(message.content)throw new Error('This response exceeds the browser control limit. Narrow the query.');
      if(!message.ok)throw Object.assign(new Error(message.error?.message||'Shared library request failed.'),message.error);
      pending.resolve(message.value);
    }catch(error){pending.reject(error);}
  }
  send(method,payload){
    const id=String(++this.sequence);return new Promise((resolve,reject)=>{
      const timer=setTimeout(()=>{this.pending.delete(id);reject(Object.assign(new Error('The library did not confirm the operation. Retry to check its receipt.'),{code:'Disconnected'}));},30000);
      this.pending.set(id,{resolve,reject,timer});try{this.port.postMessage({id,method,payload});}catch(error){clearTimeout(timer);this.pending.delete(id);reject(Object.assign(error,{code:'Disconnected'}));}
    });
  }
  async call(method,payload={}){await this.connect();return this.send(method,payload);}
}
