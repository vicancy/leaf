// Owns client identity and uncertain command receipts for every shared entity.
export class SharedCommandClient {
  constructor({bridge,storage,key}){
    Object.assign(this,{bridge,storage,key});this.pending=new Map();this.online=false;
    const previous=bridge.onEvent;
    bridge.onEvent=message=>{previous?.(message);if(message.event==='disconnected')this.online=false;};
  }
  async connect(){
    await this.bridge.connect?.();const token=this.storage.getItem(this.key);
    try{this.client=await this.bridge.call('client.open',{token});}
    catch(error){
      // An uncertain command must retain the identity that owns its receipt.
      if(error.code!=='Forbidden'||!token||this.pending.size)throw error;
      this.client=await this.bridge.call('client.open',{token:null});
    }
    this.storage.setItem(this.key,this.client.token);this.online=true;return this.client;
  }
  async command(method,payload){
    await this.connect();const signature=JSON.stringify({method,...payload});let command=this.pending.get(signature),result;
    try{
      if(command)result=await this.bridge.call('operation.receipt',{writerEpoch:command.writerEpoch,operationId:command.operationId});
      else{command={operationId:crypto.randomUUID(),writerEpoch:this.client.writerEpoch,...payload};this.pending.set(signature,command);}
      result??=await this.bridge.call(method,command);
      this.pending.delete(signature);
      if(!result.ok)throw Object.assign(new Error(result.error.message),result.error);
      return result.value;
    }catch(error){if(['Disconnected','ResyncRequired'].includes(error.code))this.online=false;throw error;}
  }
}
