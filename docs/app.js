
  import { createClient } from 'https://esm.sh/@supabase/supabase-js@2.49.10';
  const cfg=window.ZHAITOS_CONFIG;
  const box=document.getElementById('message'),form=document.getElementById('form'),button=document.getElementById('submit');
  function message(text,type=''){box.textContent=text;box.className=type;box.hidden=false}
  function invalid(text){form.hidden=true;message(text,'error')}
  if(!cfg||!/^https:\/\/[a-z0-9-]+\.supabase\.co\/?$/i.test(cfg.supabaseUrl)||!cfg.publishableKey||cfg.publishableKey.startsWith('PEGAR_')){
    invalid('Esta página aún no está configurada. El administrador debe añadir la URL y la clave pública de Supabase en config.js.');
  }else{
    const sb=createClient(cfg.supabaseUrl.replace(/\/$/,''),cfg.publishableKey,{auth:{persistSession:false,autoRefreshToken:false,detectSessionInUrl:false}});
    const query=new URLSearchParams(location.search), hash=new URLSearchParams(location.hash.slice(1));
    const recovery=hash.get('type')==='recovery'||query.get('type')==='recovery';
    async function init(){
      try{
        let error=null, session=null;
        if(hash.has('error')) throw Error(hash.get('error_description')||'El enlace es inválido o caducó.');
        if(recovery && hash.has('access_token') && hash.has('refresh_token')){
          const res=await sb.auth.setSession({access_token:hash.get('access_token'),refresh_token:hash.get('refresh_token')});error=res.error;session=res.data?.session;
        }else if(query.has('token_hash') && query.get('type')==='recovery'){
          const res=await sb.auth.verifyOtp({token_hash:query.get('token_hash'),type:'recovery'});error=res.error;session=res.data?.session;
        }else if(query.has('code')){
          // PKCE solo funciona si este mismo navegador conserva el verificador original.
          const res=await sb.auth.exchangeCodeForSession(query.get('code'));error=res.error;session=res.data?.session;
        }else throw Error('Abre esta página desde el enlace de recuperación que recibiste por correo.');
        history.replaceState(null,'',location.pathname);
        if(error) throw error;
        if(!session) throw Error('No se pudo validar la recuperación. Solicita un enlace nuevo.');
        const user=await sb.auth.getUser();
        if(user.error||!user.data?.user) throw Error('La sesión de recuperación no es válida.');
        form.hidden=false;message('Enlace verificado. Introduce tu contraseña nueva.','ok');
        form.addEventListener('submit',async ev=>{
          ev.preventDefault();const pass=document.getElementById('pass').value,confirm=document.getElementById('confirm').value;
          if(pass.length<8){message('Usa al menos 8 caracteres.','error');return}
          if(pass!==confirm){message('Las contraseñas no coinciden.','error');return}
          button.disabled=true;message('Guardando contraseña…');
          try{
            const result=await sb.auth.updateUser({password:pass});if(result.error)throw result.error;
            form.reset();form.hidden=true;message('Contraseña cambiada correctamente. Ya puedes iniciar sesión en Zhaitos Browser desde cualquier dispositivo.','ok');
            await sb.auth.signOut({scope:'local'});
          }catch(e){message('No se pudo cambiar la contraseña: '+(e.message||'Error desconocido'),'error');button.disabled=false}
        });
      }catch(e){history.replaceState(null,'',location.pathname);invalid(e.message||'Enlace inválido o caducado.')}
    }
    init();
  }
