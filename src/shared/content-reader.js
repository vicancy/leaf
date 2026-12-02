const hex=bytes=>Array.from(new Uint8Array(bytes),b=>b.toString(16).padStart(2,'0')).join('').toUpperCase();
export async function readSharedContent(bridge,opened,{close=true}={}){
  const {revision,sessionId}=opened,bytes=new Uint8Array(revision.byteLength),step=184320;
  try{
    let next=0;await Promise.all(Array.from({length:4},async()=>{while(next<bytes.length){
      const offset=next;next+=step;
      const chunk=await bridge.call('document.read',{sessionId,revisionId:revision.revisionId,offset,length:step});
      const data=Uint8Array.from(atob(chunk.data),c=>c.charCodeAt(0));
      if(chunk.revisionId!==revision.revisionId||chunk.offset!==offset||data.length!==Math.min(step,bytes.length-offset)||hex(await crypto.subtle.digest('SHA-256',data))!==chunk.sha256)throw new Error('The PDF content failed verification.');
      bytes.set(data,offset);await bridge.call('stream.ack',{sessionId,revisionId:revision.revisionId,nextOffset:offset+data.length});
    }}));
    if(hex(await crypto.subtle.digest('SHA-256',bytes))!==revision.sha256)throw new Error('The complete PDF content failed verification.');return bytes;
  }finally{if(close)await bridge.call('session.close',{sessionId}).catch(()=>{});}
}
