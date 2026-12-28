import json,time,threading,subprocess,shutil,re,os,urllib.request,urllib.error,http.server,socketserver
B='http://127.0.0.1:8096'; M='http://127.0.0.1:9911'; GUID='d793e3f9-364f-4640-9ebb-7c807bfcb90e'
fails=[]
def ok(name,c,info=''):
    print(('PASS ' if c else 'FAIL ')+name,'' if c else str(info)[:600])
    if not c: fails.append(name)
hits={}; state={'down':False}
PL='#EXTM3U\r\n#EXTINF:-1 tvg-id="a",മലയാളം One\r\nhttp://x/1.m3u8\r\n#EXTINF:-1,Two\nhttp://x/2.m3u8\n#EXTINF:-1,Three\nhttp://x/3.m3u8\n'.encode()
class H(http.server.BaseHTTPRequestHandler):
    def log_message(s,*a): pass
    def do_GET(s):
        p=s.path.split('?')[0]; hits[p]=hits.get(p,0)+1
        def out(c,b=b'',h={}):
            s.send_response(c)
            for k,v in h.items(): s.send_header(k,v)
            s.send_header('Content-Length',str(len(b))); s.end_headers(); s.wfile.write(b)
        try:
            if state['down'] or p=='/broken': out(500,b'x')
            elif p=='/slow': time.sleep(2); out(200,PL)
            elif p=='/hang': time.sleep(40); out(200,PL)
            elif p=='/redir': out(302,b'',{'Location':'/redir2'})
            elif p=='/redir2': out(301,b'',{'Location':M+'/list'})
            elif p=='/loop': out(302,b'',{'Location':'/loop'})
            elif p=='/file': out(302,b'',{'Location':'file:///etc/passwd'})
            elif p=='/html': out(200,b'<html><a href="http://a">x</a></html>')
            elif p=='/404': out(404)
            elif p=='/big':
                s.send_response(200); s.end_headers()
                for _ in range(21*16): s.wfile.write(b'#EXTINF:-1,a\n'*5042)
            else: out(200,PL)
        except OSError: pass
class S(socketserver.ThreadingMixIn,http.server.HTTPServer): daemon_threads=True
threading.Thread(target=S(('0.0.0.0',9911),H).serve_forever,daemon=True).start()
def req(m,path,body=None,tok=None,dev='adm',raw=False):
    a=f'MediaBrowser Client="Test", Device="{dev}", DeviceId="{dev}", Version="1"'+(f', Token="{tok}"' if tok else '')
    r=urllib.request.Request(B+path,method=m,data=None if body is None else json.dumps(body).encode(),headers={'Authorization':a,'Content-Type':'application/json'})
    try: x=urllib.request.urlopen(r,timeout=60)
    except urllib.error.HTTPError as e: x=e
    d=x.read()
    if not raw:
        try: d=json.loads(d)
        except Exception: d=d.decode('utf8','replace')
    return x.status,d,x.headers
def up():
    for _ in range(120):
        try:
            c,d,_h=req('GET','/System/Info/Public')
            if c==200 and isinstance(d,dict): return d
        except Exception: pass
        time.sleep(1)
    raise SystemExit('jellyfin did not start')
print('Jellyfin',up()['Version'])
for _ in range(40):
    time.sleep(1)
    if req('GET','/Startup/User')[0]==200: break
req('POST','/Startup/Configuration',{'UICulture':'en-US','MetadataCountryCode':'US','PreferredMetadataLanguage':'en'})
print('user',req('POST','/Startup/User',{'Name':'boss','Password':'pw'})[0],'complete',req('POST','/Startup/Complete')[0])
def login(n,dev):
    c,d,_=req('POST','/Users/AuthenticateByName',{'Username':n,'Pw':'pw'},dev=dev); assert c==200,(c,d); return d['AccessToken'],d['User']['Id']
A,aid=login('boss','adm')
for n in('anna','ben'): assert req('POST','/Users/New',{'Name':n,'Password':'pw'},A)[0]==200
N,nid=login('anna','anna'); Q,qid=login('ben','ben')
cfg=lambda:req('GET',f'/Plugins/{GUID}/Configuration',tok=A)[1]
def save(**k):
    c=cfg(); c.update(k); s=req('POST',f'/Plugins/{GUID}/Configuration',c,A)[0]; assert s==204,s
def snap():
    r={}
    for p in('/TorviaSearch/Status','/TorviaSearch/Adds','/TorviaPush/Config','/TorviaPush/Messages','/TorviaPush/Admin/Status','/PhoenicxTorBox/Status','/PhoenicxTorBox/Test','/PhoenicxTorBox/Play/t/1/0?sig=bad','/TorviaSearch/Search?query=x'):
        for w,t,dv in(('admin',A,'adm'),('anna',N,'anna'),('ben',Q,'ben')):
            c,d,_=req('GET',p,tok=t,dev=dv); r[p+' '+w]=(c,re.sub(r'2\.0\.0\.\d|\d{4}-\d\d-\d\dT[^"\']+','V',json.dumps(d,sort_keys=True)))
    return r
# ---- old version with saved settings, then the upgrade
save(TmdbApiKey='tm',Tags='movies,kids',AllowedUserIds=[nid],PushRemovals=False,DailyLimitPerUser=7,PublicServerUrl='http://pub.example')
ok('old version has no Live TV',req('GET','/TorviaLive/Playlists',tok=A)[0]==404)
old=cfg(); before=snap()
d0='/tmp/jf/config/plugins/configurations/'; x=[d0+i for i in os.listdir(d0) if 'torbox' in i.lower()][0]
ok('old config file lacks new fields','LivePlaylists' not in open(x).read())
subprocess.run(['docker','stop','jf'],check=True,capture_output=True); shutil.copy('out/PhoenicxTorBox.dll','/tmp/jf/config/plugins/Torvia/PhoenicxTorBox.dll')
mj='/tmp/jf/config/plugins/Torvia/meta.json'
if os.path.exists(mj): os.remove(mj)
subprocess.run(['docker','start','jf'],check=True,capture_output=True); up(); time.sleep(8)
new=cfg()
ok('old config loads, all values kept',all(new.get(k)==v for k,v in old.items()),{k:(v,new.get(k)) for k,v in old.items() if new.get(k)!=v})
ok('defaults',new.get('LivePlaylists')==[] and new.get('LiveAllowAllUsers') is False and new.get('LiveAllowedUserIds')==[],new)
after=snap(); ok('other endpoints answer the same',before==after,{k:(before[k],after[k]) for k in before if before[k]!=after[k]})
L=lambda t,d:req('GET','/TorviaLive/Playlists',tok=t,dev=d)
T=lambda i,t,d:req('GET',f'/TorviaLive/Playlists/{i}/m3u',tok=t,dev=d,raw=True)
P=lambda n,u,e=True:{'Name':n,'Url':u,'Enabled':e}
ok('nothing set -> empty',L(N,'anna')[:2]==(200,{'playlists':[]}))
ok('no sign-in -> 401',L(None,'zz')[0]==401)
S1=M+'/list?username=bob&password=SECRETPW'
save(LivePlaylists=[P('Family TV',S1),P('',M+'/slow?password=SECRETPW'),P('Off',M+'/list?3',False),P('Empty',''),P('Broken',M+'/broken?password=SECRETPW'),P('Sixth',M+'/list?6')],LiveAllowedUserIds=[nid.upper()])
c,d,h=L(N,'anna'); pl=d['playlists']; print(d)
ok('allowed user: slot order, default name, 6th ignored',[p['name'] for p in pl]==['Family TV','Live TV','Broken'],d)
ok('ids 12 letters/digits, only id+name',all(re.fullmatch('[0-9a-f]{12}',p['id']) and set(p)=={'id','name'} for p in pl))
ok('no-store',h['Cache-Control']=='no-store',h['Cache-Control'])
ok('not-allowed user empty',L(Q,'ben')[:2]==(200,{'playlists':[]})); ok('unselected admin empty',L(A,'adm')[1]=={'playlists':[]})
i=pl[0]['id']; c,b,h=T(i,N,'anna')
ok('m3u unchanged',c==200 and b==PL,(c,b[:80])); ok('content type',h['Content-Type']=='audio/x-mpegurl',h['Content-Type'])
T(i,N,'anna'); ok('kept in memory',hits['/list']==1,hits)
for w,t,dv in(('ben',Q,'ben'),('admin',A,'adm')):
    c,b,_=T(i,t,dv); ok('m3u 404 for '+w,c==404 and 'error' in json.loads(b),(c,b))
c,b,_=T('zzz',N,'anna'); ok('unknown id 404',c==404 and 'error' in json.loads(b),b)
c,b,_=T(pl[2]['id'],N,'anna'); ok('broken source 502',c==502 and 'error' in json.loads(b) and b'SECRET' not in b,(c,b)); print(b)
rs=[]; th=[threading.Thread(target=lambda:rs.append(T(pl[1]['id'],N,'anna')[0])) for _ in range(6)]
for t in th: t.start()
for t in th: t.join()
ok('one download at a time',rs==[200]*6 and hits['/slow']==1,(rs,hits))
save(LiveAllowAllUsers=True); ok('all users on',all(len(L(t,dv)[1]['playlists'])==3 for t,dv in((N,'anna'),(Q,'ben'),(A,'adm'))))
save(LiveAllowAllUsers=False,LiveAllowedUserIds=[aid]); ok('selected admin yes, anna now no',len(L(A,'adm')[1]['playlists'])==3 and L(N,'anna')[1]=={'playlists':[]}); ok('m3u refused at once',T(i,N,'anna')[0]==404)
save(LiveAllowedUserIds=[nid]); s=cfg()['LivePlaylists']; s[0]['Enabled']=False; save(LivePlaylists=s)
ok('slot off',[p['name'] for p in L(N,'anna')[1]['playlists']]==['Live TV','Broken'] and T(i,N,'anna')[0]==404)
s[0]['Enabled']=True; save(LivePlaylists=s); ok('same link, same id',L(N,'anna')[1]['playlists'][0]['id']==i)
s[0]['Name']='New name'; save(LivePlaylists=s); ok('rename keeps id',L(N,'anna')[1]['playlists'][0]['id']==i)
s[0]['Url']=M+'/list?new'; save(LivePlaylists=s); i2=L(N,'anna')[1]['playlists'][0]['id']; ok('link changed, id changes',i2!=i and T(i,N,'anna')[0]==404 and T(i2,N,'anna')[0]==200)
def chk(u,t=A,d='adm'): return req('POST','/TorviaLive/Admin/Check',{'url':u},t,d)
ok('check ok',chk(S1)[:2]==(200,{'ok':True,'channels':3}),chk(S1)); ok('check via redirects',chk(M+'/redir')[1].get('channels')==3)
for u in('/broken?password=SECRETPW','/404','/html','/loop','/file','/big','/hang'):
    t0=time.time(); c,d,_=chk(M+u); print('  ',u,d,round(time.time()-t0,1)); ok('check '+u.split('?')[0],c==200 and d['ok'] is False and d['error'] and time.time()-t0<23,(c,d))
for u in('ftp://x/a','file:///etc/passwd','','abc','http://no-such-host.invalid/x?password=SECRETPW'):
    c,d,_=chk(u); ok('check rejects '+u[:12],c==200 and d['ok'] is False and 'SECRET' not in d['error'],(c,d)); print('  ',d)
ok('check: user refused',chk(S1,N,'anna')[0]==403)
gh='https://github.com/hansonds/Iptvphoenicx/blob/main/README.md'; print('github blob:',chk(gh)[1])
T(i2,N,'anna'); t0=time.time()
# ---- settings page
def page_test():
    from playwright.sync_api import sync_playwright
    os.makedirs('shots',exist_ok=True)
    with sync_playwright() as pw:
        b=pw.chromium.launch(); pg=b.new_page(viewport={'width':1280,'height':1100}); errs=[]
        pg.on('pageerror',lambda e:errs.append(str(e))); pg.on('dialog',lambda d:(errs.append('dialog '+d.message),d.dismiss()))
        try:
            evil='"><img src=x onerror=alert(1)>'; s=cfg()['LivePlaylists']; s[3]=P(evil,''); save(LivePlaylists=s); keep=cfg()
            pg.goto(B+'/web/'); pg.wait_for_timeout(8000); pg.screenshot(path='shots/login.png')
            if not pg.locator('#txtManualName').is_visible(): pg.locator('.btnManual').first.click()
            pg.fill('#txtManualName','boss'); pg.fill('#txtManualPassword','pw'); pg.keyboard.press('Enter'); pg.wait_for_timeout(5000)
            name=[p for p in req('GET','/web/ConfigurationPages',tok=A)[1] if (p.get('PluginId') or '').replace('-','')==GUID.replace('-','')][0]['Name']
            pg.goto(B+'/web/#/configurationpage?name='+name); pg.wait_for_selector('.tv-tab[data-tab=live]',timeout=60000); pg.wait_for_timeout(3000)
            pg.click('.tv-tab[data-tab=live]'); pg.wait_for_timeout(500)
            ok('page: 5 slots, names filled',pg.locator('.lvSlot').count()==5 and pg.input_value('#lvName0')=='New name')
            ok('page: names escaped',pg.input_value('#lvName3')==evil and pg.locator('.lvSlot img').count()==0)
            ok('page: users, admin selectable',pg.locator('.lvUser').count()==3 and pg.locator('.lvUser:disabled').count()==0 and pg.locator('.lvUser:checked').count()==1)
            pg.locator('.lvCheck').nth(0).click(); pg.wait_for_timeout(1500); t=pg.locator('.lvSlot .tv-note').nth(0).inner_text(); ok('page: check shows channels','3 channels' in t,t)
            pg.locator('.lvCheck').nth(4).click(); pg.wait_for_timeout(1500); print('   page error text:',pg.locator('.lvSlot .tv-note').nth(4).inner_text())
            pg.fill('#lvUrl2',gh); pg.locator('#lvUrl2').blur(); raw='https://raw.githubusercontent.com/hansonds/Iptvphoenicx/main/README.md'; ok('page: blob -> raw',pg.input_value('#lvUrl2')==raw,pg.input_value('#lvUrl2'))
            pg.screenshot(path='shots/live.png',full_page=True)
            sub='#TorviaLiveForm button[type=submit]'
            pg.fill('#lvUrl3','ftp://bad'); pg.click(sub); pg.wait_for_timeout(1000); ok('page: bad link not saved',cfg()['LivePlaylists'][2]['Url']==keep['LivePlaylists'][2]['Url'])
            pg.fill('#lvUrl3',''); pg.fill('#lvName2','Git'); pg.locator('.lvUser:not(:checked)').first.evaluate('e=>e.click()'); pg.click(sub); pg.wait_for_timeout(2500)
            n=cfg(); ok('page: live tab saved',n['LivePlaylists'][2]['Name']=='Git' and n['LivePlaylists'][2]['Url']==raw and len(n['LivePlaylists'])==5 and len(n['LiveAllowedUserIds'])==2,n)
            ok('page: live save leaves other settings',all(n[k]==v for k,v in keep.items() if not k.startswith('Live')))
            for tab,form in(('main','PhoenicxTorBoxForm'),('search','TorviaSearchForm'),('push','TorviaPushForm')):
                pg.evaluate(f"document.querySelector('.tv-tab[data-tab={tab}]').click()"); pg.wait_for_timeout(300); pg.locator(f'#{form} button[type=submit]').evaluate('e=>e.click()'); pg.wait_for_timeout(2500); m=cfg()
                ok(f'page: saving {tab} keeps Live TV',all(m[k]==n[k] for k in n if k.startswith('Live')))
                ok(f'page: saving {tab} keeps the rest',all(m[k]==n[k] for k in n),{k:(n[k],m[k]) for k in n if m[k]!=n[k]})
            ok('page: no script errors',not errs,errs)
            pg.set_viewport_size({'width':400,'height':900}); pg.evaluate("document.querySelector('.tv-tab[data-tab=live]').click()"); pg.wait_for_timeout(400); pg.screenshot(path='shots/live-phone.png')
        except Exception as e:
            pg.screenshot(path='shots/error.png'); ok('page test ran',False,e)
        b.close()
page_test()
save(LiveAllowedUserIds=[nid])
# ---- source fails after the 10 minutes
state['down']=True; n0=hits['/list']; w=max(0,605-(time.time()-t0)); print('waiting',round(w)); ok('good while fresh',T(i2,N,'anna')[0]==200 and hits['/list']==n0); time.sleep(w)
c,b,_=T(i2,N,'anna'); ok('source down later: last good copy',c==200 and b==PL and hits['/list']>n0,(c,hits)); state['down']=False
subprocess.run(['docker','restart','jf'],check=True,capture_output=True); up(); time.sleep(8)
ok('settings survive restart',L(N,'anna')[1]['playlists'][0]['id']==i2)
log=subprocess.run('docker logs jf 2>&1; cat /tmp/jf/config/log/*.log',shell=True,capture_output=True,text=True).stdout
ok('no secrets in log','SECRETPW' not in log); print([l for l in log.splitlines() if 'Live TV' in l][:3])
print('FAILED:',fails or 'none'); raise SystemExit(bool(fails))
