package com.wushizip.android;

import android.app.*;
import android.content.*;
import android.net.Uri;
import android.os.*;
import android.provider.DocumentsContract;
import android.provider.OpenableColumns;
import android.database.Cursor;
import android.graphics.Color;
import android.widget.*;
import android.view.View;
import android.text.TextUtils;
import com.wushizip.core.*;
import dev.hatchzip.app.engine.Native;
import org.json.*;
import java.io.*;
import java.util.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicBoolean;

/** Folder-like archive browsing plus independent, journaled HatchZip tasks. */
public final class ArchiveToolsActivity extends Activity {
    private static final int PICK=1,OUTPUT=2;
    private final ExecutorService worker=Executors.newSingleThreadExecutor();
    private final AtomicBoolean stop=new AtomicBoolean();
    private final List<Button> actions=new ArrayList<>();
    private Uri source;private String displayName="",folder="";private volatile String run;private volatile long handle;
    private File staged;private boolean busy;
    private final ArrayList<String> completedSources=new ArrayList<>();
    private File nativeResults(){File parent=new File(getNoBackupFilesDir(),"hatchzip-results");parent.mkdirs();return parent;}
    private final List<ArchiveCatalog.Entry> entries=new ArrayList<>(),shown=new ArrayList<>();
    private EditText password,filter;
    private TextView status,sourceLabel,outputLabel,folderLabel,selectionLabel;
    private ListView list;private ProgressBar progress;
    private Button pause,up,save,preview;
    private SharedPreferences prefs;
    private ScrollView toolsPage;
    private LinearLayout browser;
    private boolean browsing, repairAfterPicking;
    private List<ArchiveCatalog.Entry> saveAfterPicking;
    private int dp(int value){return (int)(value*getResources().getDisplayMetrics().density+.5f);}
    private LinearLayout column(){LinearLayout row=new LinearLayout(this);row.setOrientation(LinearLayout.VERTICAL);return row;}
    private TextView label(String value){TextView view=new TextView(this);view.setText(value);view.setPadding(0,dp(5),0,dp(5));return view;}
    private void section(LinearLayout parent,String title){
        TextView heading=label(title);heading.setTextSize(18);heading.setTypeface(null,android.graphics.Typeface.BOLD);
        heading.setPadding(0,dp(12),0,dp(4));if(Build.VERSION.SDK_INT>=28)heading.setAccessibilityHeading(true);parent.addView(heading);
    }
    private Button button(String title){
        Button button=new Button(this);button.setText(title);button.setAllCaps(false);
        button.setMinHeight(dp(48));UiEffects.apply(button);return button;
    }
    private Button action(LinearLayout parent,String title,Runnable click){
        Button button=button(title);button.setOnClickListener(v->{if(!busy)click.run();});
        LinearLayout.LayoutParams size=parent.getOrientation()==LinearLayout.VERTICAL
                ?new LinearLayout.LayoutParams(-1,-2):new LinearLayout.LayoutParams(0,-2,1);
        parent.addView(button,size);actions.add(button);return button;
    }
    public void onCreate(Bundle state){
        super.onCreate(state);prefs=getSharedPreferences("settings",MODE_PRIVATE);
        LinearLayout root=column();root.setPadding(dp(16),dp(10),dp(16),dp(10));root.setBackgroundColor(Color.rgb(243,246,251));setContentView(root);
        String uri=getIntent().getStringExtra("source");
        if(uri!=null){source=Uri.parse(uri);displayName=getIntent().getStringExtra("name");if(TextUtils.isEmpty(displayName))displayName=name(source);}
        toolsPage=new ScrollView(this);root.addView(toolsPage,new LinearLayout.LayoutParams(-1,0,1));
        LinearLayout tools=column();toolsPage.addView(tools);createToolsPage(tools);
        browser=column();root.addView(browser,new LinearLayout.LayoutParams(-1,0,1));createBrowser();showBrowser(false);
        progress=new ProgressBar(this,null,android.R.attr.progressBarStyleHorizontal);root.addView(progress);progress.setVisibility(View.GONE);
        pause=button("暂停当前操作");pause.setVisibility(View.GONE);
        pause.setOnClickListener(v->{stop.set(true);pause.setEnabled(false);String active=run;if(active!=null)try{Native.cancel(active);}catch(Throwable ignored){}showStatus("正在停止当前操作。可续解压的任务会保留进度。");});
        root.addView(pause);
        status=label("");status.setMaxLines(3);status.setEllipsize(TextUtils.TruncateAt.END);status.setVisibility(View.GONE);root.addView(status);
        try{answer(Native.init(new File(getNoBackupFilesDir(),"hatchzip").getAbsolutePath()));}catch(Throwable error){showStatus("原生续解压组件不可用："+error.getMessage());}
    }
    private void createToolsPage(LinearLayout tools){
        section(tools,"压缩包与保存位置");
        sourceLabel=label("");tools.addView(sourceLabel);updateSourceLabel();
        action(tools,"选择压缩包",this::pick);
        outputLabel=label("");tools.addView(outputLabel);updateOutputLabel();
        action(tools,"选择保存位置",this::pickOutput);
        password=new EditText(this);password.setHint("压缩包密码（如有）");PasswordFields.configure(password);
        password.setText(getIntent().getStringExtra("password"));
        LinearLayout secret=new LinearLayout(this);secret.addView(password,new LinearLayout.LayoutParams(0,-2,1));
        Button show=button("显示密码");secret.addView(show);actions.add(show);
        show.setOnClickListener(v->show.setText(PasswordFields.toggle(password)?"隐藏密码":"显示密码"));
        tools.addView(secret);tools.addView(label("只使用这里输入的密码，不会自动尝试密码本。"));
        section(tools,"浏览和选取");
        action(tools,"查看压缩包内容",this::load);tools.addView(label("可浏览文件夹、预览单个文件，或仅保存所选内容。"));
        section(tools,"解压和恢复");
        action(tools,"保留原包解压",()->start(false));tools.addView(label("解压全部内容，保留原压缩包。"));
        action(tools,"边解压边回收空间",()->start(true));tools.addView(label("支持原地处理时会逐步清空原包。暂停后请保留应用和任务记录。"));
        action(tools,"查看未完成任务",this::pending);tools.addView(label("继续解压、继续保存结果，或恢复剩余压缩包。"));
        action(tools,"修复 ZIP 的 CRC 错误",this::repairCrc);
        tools.addView(label("核对文件内容与两处 CRC 记录，另存修复包和报告。已丢失的数据需要重新下载。"));
        action(tools,"从损坏 ZIP 找回文件",this::salvage);tools.addView(label("尝试找回还能读取并通过校验的文件，保留原 ZIP。"));
    }
    private void repairCrc(){
        if(source==null){repairAfterPicking=true;pick();return;}
        if(prefs.getString("output","").isEmpty()){repairAfterPicking=true;pickOutput();return;}
        new AlertDialog.Builder(this).setTitle("修复 ZIP 的 CRC 错误")
            .setMessage("适用于未加密、中央目录可读的 ZIP。只将大小正确且通过至少一处 CRC 校验的文件写入新包。无法验证的文件会列入报告，原包不变。")
            .setPositiveButton("检查并另存 ZIP",(d,w)->work(()->{
                verifyOutput();
                message("正在读取 ZIP…");
                File input=staged();
                File results=new File(getFilesDir(),"results");results.mkdirs();
                File output=Restorers.unique(results,"ZIP校验修复");
                ZipRepair.Result result=ZipRepair.rebuild(input,output,stop::get,this::message);
                export(output);
                message(result.summary()+"。已另存 ZIP 和修复报告。");
            })).setNegativeButton("取消",null).show();
    }
    private void createBrowser(){
        LinearLayout navigation=new LinearLayout(this);browser.addView(navigation);
        action(navigation,"返回归档工具",()->{showBrowser(false);showStatus("");});
        up=action(navigation,"返回上级文件夹",this::goUp);
        folderLabel=label("");folderLabel.setMaxLines(2);folderLabel.setEllipsize(TextUtils.TruncateAt.END);browser.addView(folderLabel);
        filter=new EditText(this);filter.setSingleLine(true);filter.setHint("筛选当前文件夹");browser.addView(filter);
        filter.addTextChangedListener(new android.text.TextWatcher(){public void beforeTextChanged(CharSequence s,int a,int c,int d){}public void onTextChanged(CharSequence s,int a,int b,int c){refresh();}public void afterTextChanged(android.text.Editable s){}});
        list=new ListView(this);list.setChoiceMode(ListView.CHOICE_MODE_MULTIPLE);browser.addView(list,new LinearLayout.LayoutParams(-1,0,1));
        list.setOnItemClickListener((parent,view,index,id)->{if(busy)return;ArchiveCatalog.Entry item=shown.get(index);if(item.directory)browseFolder(item.path+"/");else updateSelection();});
        list.setOnItemLongClickListener((parent,view,index,id)->{if(!busy){list.setItemChecked(index,!list.isItemChecked(index));updateSelection();}return true;});
        selectionLabel=label("");browser.addView(selectionLabel);
        LinearLayout selectionActions=new LinearLayout(this);browser.addView(selectionActions);
        save=action(selectionActions,"保存所选内容",()->extract(false));
        preview=action(selectionActions,"预览所选文件",()->extract(true));
    }
    private void updateSourceLabel(){sourceLabel.setText(source==null?"尚未选择压缩包":"压缩包："+displayName);}
    private void updateOutputLabel(){outputLabel.setText(prefs.getString("output","").isEmpty()?"尚未选择保存文件夹":"已选择保存文件夹");}
    private void showBrowser(boolean show){
        browsing=show;toolsPage.setVisibility(show?View.GONE:View.VISIBLE);browser.setVisibility(show?View.VISIBLE:View.GONE);
        if(show)updateSelection();
    }
    private void browseFolder(String value){folder=value;if(filter.length()==0)refresh();else filter.setText("");}
    private void goUp(){if(folder.isEmpty())return;String current=folder.substring(0,folder.length()-1);browseFolder(current.substring(0,current.lastIndexOf('/')+1));}
    private void updateSelection(){
        int count=0;boolean file=false;
        android.util.SparseBooleanArray positions=list.getCheckedItemPositions();
        for(int i=0;positions!=null&&i<positions.size();i++){
            int index=positions.keyAt(i);
            if(positions.valueAt(i)&&index<shown.size()){count++;file=!shown.get(index).directory;}
        }
        boolean canPreview=count==1&&file;
        up.setEnabled(!busy&&!folder.isEmpty());save.setEnabled(!busy&&count>0);preview.setEnabled(!busy&&canPreview);
        selectionLabel.setText(count==0?"点文件勾选；点文件夹进入，长按可勾选文件夹。"
                :"已选 "+count+" 项。"+(canPreview?"预览只提取该文件用于打开。":"一次只能预览一个文件。"));
    }
    private static Object answer(String text)throws Exception{JSONObject object=new JSONObject(text);if(object.has("err"))throw new IOException(object.getJSONObject("err").optString("message","组件错误"));return object.opt("ok");}
    private String tool(){return new File(getApplicationInfo().nativeLibraryDir,"lib7zrunner.so").getAbsolutePath();}
    private void pick(){Intent intent=new Intent(Intent.ACTION_OPEN_DOCUMENT).setType("*/*").addCategory(Intent.CATEGORY_OPENABLE);intent.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION|Intent.FLAG_GRANT_WRITE_URI_PERMISSION|Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION);startActivityForResult(intent,PICK);}
    private void pickOutput(){Intent intent=new Intent(Intent.ACTION_OPEN_DOCUMENT_TREE).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION|Intent.FLAG_GRANT_WRITE_URI_PERMISSION|Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION);startActivityForResult(intent,OUTPUT);}
    protected void onActivityResult(int request,int result,Intent intent){
        super.onActivityResult(request,result,intent);
        List<ArchiveCatalog.Entry> selection=request==OUTPUT?saveAfterPicking:null;
        boolean resumeRepair=repairAfterPicking && (request==OUTPUT || request==PICK);
        repairAfterPicking=false;
        if(request==OUTPUT)saveAfterPicking=null;
        if(result!=RESULT_OK||intent==null||intent.getData()==null)return;
        Uri uri=intent.getData();
        try{getContentResolver().takePersistableUriPermission(uri,intent.getFlags()&(Intent.FLAG_GRANT_READ_URI_PERMISSION|Intent.FLAG_GRANT_WRITE_URI_PERMISSION));}catch(SecurityException ignored){}
        if(request==OUTPUT){
            prefs.edit().putString("output",uri.toString()).apply();updateOutputLabel();
            showStatus("已选择保存文件夹");if(selection!=null)extractChosen(selection,false);
        }else if(request==PICK){
            source=uri;displayName=name(uri);clearStaged();entries.clear();updateSourceLabel();browseFolder("");showStatus("");
        }
        if(resumeRepair)repairCrc();
    }
    private String name(Uri uri){try(Cursor cursor=getContentResolver().query(uri,new String[]{OpenableColumns.DISPLAY_NAME},null,null,null)){if(cursor!=null&&cursor.moveToFirst())return cursor.getString(0);}catch(Exception ignored){}return "archive";}
    private void busy(boolean value){
        busy=value;for(Button button:actions)button.setEnabled(!value);
        password.setEnabled(!value);filter.setEnabled(!value);list.setEnabled(!value);
        pause.setEnabled(value);pause.setVisibility(value?View.VISIBLE:View.GONE);
        progress.setIndeterminate(value);progress.setVisibility(value?View.VISIBLE:View.GONE);
        updateSelection();
    }
    private interface Work{void run()throws Exception;}
    private void work(Work work){if(busy)return;stop.set(false);busy(true);worker.execute(()->{try{work.run();}catch(Throwable error){message((stop.get()?"已暂停。":"未完成：")+error.getMessage()+"；原包和恢复记录请保留");}finally{if(isFinishing())clearStaged();runOnUiThread(()->busy(false));}});}
    private void showStatus(String text){status.setText(text);status.setVisibility(TextUtils.isEmpty(text)?View.GONE:View.VISIBLE);}
    private void message(String text){runOnUiThread(()->showStatus(text));}
    private void requireSource()throws IOException{if(source==null)throw new IOException("请先选择归档");}
    private File staged()throws Exception{
        requireSource();if(staged!=null&&staged.isFile())return staged;File root=new File(getCacheDir(),"archive-browse/"+UUID.randomUUID());root.mkdirs();String safe=new File(displayName.replace('\\','/')).getName();if(safe.isEmpty()||safe.equals(".")||safe.equals(".."))safe="archive";File file=new File(root,safe);boolean complete=false;
        try(InputStream input=getContentResolver().openInputStream(source);OutputStream output=new BufferedOutputStream(new FileOutputStream(file))){if(input==null)throw new IOException("无法读取来源");byte[] buffer=new byte[1024*1024];int count;while((count=input.read(buffer))!=-1){if(stop.get())throw new InterruptedIOException("已取消");output.write(buffer,0,count);}complete=true;}finally{if(!complete)ArchiveEngine.remove(root);}staged=file;return file;
    }
    private void load(){
        if(source==null){pick();return;}
        final String pwd=password.getText().toString();showStatus("正在读取压缩包目录…");
        work(()->{List<ArchiveCatalog.Entry> loaded=ArchiveCatalog.list(tool(),staged(),pwd,stop::get);
            runOnUiThread(()->{entries.clear();entries.addAll(loaded);browseFolder("");showStatus("");showBrowser(true);});});
    }
    private void refresh(){
        if(list==null)return;
        shown.clear();shown.addAll(ArchiveCatalog.children(entries,folder,filter.getText().toString()));
        List<String> labels=new ArrayList<>();
        for(ArchiveCatalog.Entry item:shown)labels.add((item.directory?"📁 ":"")+item.name()+(item.directory?"":String.format(Locale.ROOT," · %.1f MiB",item.size/1048576.0))+(item.link?" [链接]":""));
        list.clearChoices();list.setAdapter(new ArrayAdapter<>(this,android.R.layout.simple_list_item_multiple_choice,labels));
        String path=folder.isEmpty()?"根目录":"/"+folder;
        folderLabel.setText(path+" · "+(shown.isEmpty()?(filter.length()>0?"无匹配内容":"此文件夹没有内容"):shown.size()+" 项"));
        updateSelection();
    }
    private void extract(boolean open){
        List<ArchiveCatalog.Entry> chosen=new ArrayList<>();for(int i=0;i<shown.size();i++)if(list.isItemChecked(i))chosen.add(shown.get(i));
        if(chosen.isEmpty()){message("请先勾选条目；长按可选择文件夹");return;}if(open&&(chosen.size()!=1||chosen.get(0).directory)){message("打开预览时请选择单个文件");return;}
        if(open){String path=chosen.get(0).path.toLowerCase(Locale.ROOT);if(!path.matches(".*\\.(txt|md|json|xml|csv|log|pdf|png|jpg|jpeg|gif|bmp|webp|mp3|mp4|mkv|wav|flac|ogg|mov)$")){message("此文件类型请先提取，再从文件管理器打开");return;}if(chosen.get(0).size>512L*1024*1024){new AlertDialog.Builder(this).setMessage("文件超过512 MiB，预览会占用相应空间。继续？").setPositiveButton("继续",(d,w)->extractChosen(chosen,true)).setNegativeButton("取消",null).show();return;}}
        extractChosen(chosen,open);
    }
    private void extractChosen(List<ArchiveCatalog.Entry> chosen,boolean open){
        if(!open&&prefs.getString("output","").isEmpty()){saveAfterPicking=chosen;pickOutput();return;}String pwd=password.getText().toString();List<ArchiveCatalog.Entry> catalog=new ArrayList<>(entries);
        work(()->{File results=new File(getFilesDir(),"results");results.mkdirs();File output=ArchiveCatalog.extract(tool(),staged(),catalog,chosen,pwd,results,stop::get);
            if(open){File target=new File(output,chosen.get(0).path);String relative=target.getCanonicalPath().substring(results.getCanonicalPath().length()+1);Uri.Builder builder=new Uri.Builder().scheme("content").authority("com.wushizip.android.results");for(String segment:relative.split("/"))builder.appendPath(segment);Uri uri=builder.build();runOnUiThread(()->{try{startActivity(Intent.createChooser(new Intent(Intent.ACTION_VIEW).setDataAndType(uri,ResultStorage.mime(target.getName())).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION),"打开归档文件"));}catch(Exception error){message(error.getMessage());}});message("只提取了所选文件；可在查看结果中导出。");}
            else{export(output);message("所选内容已保存到系统目录，原包保留");}
        });
    }
    private void export(File output)throws Exception{ResultStorage storage=new ResultStorage(this);Uri parent=storage.outputParent(prefs.getString("output",""),source);Uri saved=storage.export(output,parent,stop::get);if(!prefs.edit().putString("lastExportedResult",saved.toString()).commit())throw new IOException("位置保存失败，应用内副本已保留");ResultDelivery.release(new File(getFilesDir(),"results"),output);message("结果位置："+saved);}
    private void completed(){String value=source.toString();if(!completedSources.contains(value))completedSources.add(value);runOnUiThread(()->setResult(RESULT_OK,new Intent().putStringArrayListExtra("completedSources",new ArrayList<>(completedSources))));}
    private void exportNative(String key,File output)throws Exception{
        String marker="hatchzip-exported-"+key;
        if(!key.matches("[a-zA-Z0-9_-]+"))throw new IOException("无效的续导出任务编号");
        File ledger=new File(nativeResults(),key+".export-log");
        if(prefs.getString(marker,"").isEmpty()){
            ResultStorage storage=new ResultStorage(this);Uri parent=storage.outputParent(prefs.getString("output",""),source);
            Uri saved;
            try(NativeExportJournal journal=new NativeExportJournal(ledger)){saved=new ResumableDelivery<Uri>(storage,journal,stop::get).export(output,parent);}
            if(!prefs.edit().putString("lastExportedResult",saved.toString()).putString(marker,saved.toString()).commit())throw new IOException("结果已导出，但位置保存失败；原生结果与恢复记录保留");
        }
        answer(Native.finish(key));
        // A crash before finish leaves both the finished record and complete
        // local result. After finish, this copy is safe to remove.
        ResultDelivery.release(nativeResults(),output);
        ledger.delete();
        prefs.edit().remove(marker).apply();
    }
    private void verifyOutput()throws Exception{ResultStorage storage=new ResultStorage(this);Uri parent=storage.outputParent(prefs.getString("output",""),source);if(parent==null)throw new IOException("请先授权系统输出目录");Uri probe=storage.create(parent,".wushiZIP-write-check-"+UUID.randomUUID(),false);if(probe==null)throw new IOException("输出目录不可写");try(OutputStream stream=storage.open(probe)){if(stream==null)throw new IOException("输出目录无法写入");stream.write(0);stream.flush();}finally{storage.delete(probe);}}
    private void start(boolean reclaim){
        if(source==null){pick();return;}
        try{
            JSONArray records=(JSONArray)answer(Native.listRuns());
            for(int i=0;i<records.length();i++){
                JSONObject item=records.getJSONObject(i);
                if(source.toString().equals(item.optString("documentUri"))&&!(item.optBoolean("finished")&&!item.optBoolean("started"))){
                    showPendingActions(item);return;
                }
            }
        }catch(Exception error){message(error.getMessage());return;}
        startExtraction(reclaim,null);
    }
    private void startExtraction(boolean reclaim,JSONObject previous){
        if(prefs.getString("output","").isEmpty()){pickOutput();return;}
        String pwd=password.getText().toString();
        boolean saving=previous!=null&&previous.optBoolean("finished")&&previous.optBoolean("started");
        if(reclaim&&!saving){
            new AlertDialog.Builder(this).setTitle("确认边解压边回收空间")
                    .setMessage("原压缩包会在解压过程中被改写并逐步清空。暂停后请保留应用和任务记录，才能继续解压或恢复剩余压缩包。请只对能重新获取的压缩包使用此功能。")
                    .setPositiveButton(previous==null?"解压并回收空间":"继续解压并回收空间",(d,w)->begin(true,pwd,previous))
                    .setNegativeButton("取消",null).show();
        }else begin(reclaim,pwd,previous);
    }
    private void begin(boolean reclaim,String pwd,JSONObject previous){work(()->{
        requireSource();String output;JSONArray recorded=(JSONArray)answer(Native.listRuns());JSONObject existing=previous;for(int i=0;i<recorded.length();i++){JSONObject item=recorded.getJSONObject(i);if(source.toString().equals(item.optString("documentUri")))existing=item;}
        verifyOutput();
        if(existing!=null&&existing.optBoolean("finished")&&!existing.optBoolean("started")){answer(Native.finish(existing.getString("run")));existing=null;}
        output=existing==null?new File(nativeResults(),"续解压-"+UUID.randomUUID()).getAbsolutePath():existing.getString("outputDir");
        if(existing!=null&&existing.optBoolean("finished")){File result=new File(output);exportNative(existing.getString("run"),result);completed();message("已完成任务的结果已补导出；原包若已清空，请从文件管理器检查后移除");return;}
        boolean inPlace=existing==null?reclaim:existing.optBoolean("inPlace");
        try(ParcelFileDescriptor descriptor=getContentResolver().openFileDescriptor(source,inPlace?"rw":"r")){if(descriptor==null)throw new IOException("无法打开归档");boolean primary=primary(descriptor);JSONObject opened=(JSONObject)answer(Native.open(descriptor.detachFd(),source.toString(),displayName,primary));handle=opened.getLong("handle");}
        try{
            JSONObject plan=(JSONObject)answer(Native.plan(handle,output,pwd,false));if(plan.getLong("needed")>plan.getLong("free"))throw new IOException("空间不足，需要"+plan.getLong("needed")+"字节");if(reclaim&&plan.optBoolean("archiveKeptWhole"))message("此来源不支持原地回收，将保留原包并使用完整输出空间");
            run=(String)answer(Native.start(handle,output,pwd,prefs.getString("output",""),false));
            try{HatchService.begin(this,run);}catch(RuntimeException denied){answer(Native.cancel(run));throw new IOException("系统拒绝后台服务，任务已请求暂停",denied);}
            JSONObject state;do{state=(JSONObject)answer(Native.progress(run));long total=state.optLong("bytesTotal"),done=state.optLong("bytesDone"),freed=state.optLong("bytesFreed");message(String.format(Locale.ROOT,"%.1f%% · 已回收 %.1f MiB",total==0?0:done*100.0/total,freed/1048576.0));if(stop.get())answer(Native.cancel(run));if(!"Running".equals(state.optString("state")))break;Thread.sleep(200);}while(true);
            if(!"Finished".equals(state.getString("state")))throw new IOException(state.has("error")&&!state.isNull("error")?state.getJSONObject("error").optString("message"): "任务已暂停，可在未完成任务中继续");
            // Export first. If this fails, the finished native record and complete output remain recoverable.
            if(stop.get())throw new InterruptedIOException("原生解压已完成，结果保留待补导出");exportNative(run,new File(output));
            if(state.optBoolean("archiveEmptied"))deleteEmpty(state.optLong("archiveInode"));
            completed();message("已保存到系统目录，任务已完成");
        }finally{HatchService.end(this);if(handle!=0){Native.release(handle);handle=0;}run=null;}
    });}
    private boolean primary(ParcelFileDescriptor file){try{String path=android.system.Os.readlink("/proc/self/fd/"+file.getFd());return path.startsWith("/storage/emulated/")||path.matches("^/mnt/(user|pass_through|installer|androidwritable)/[0-9]+/emulated/.*")||path.startsWith("/data/media/");}catch(Exception error){return false;}}
    private void deleteEmpty(long inode){try(ParcelFileDescriptor file=getContentResolver().openFileDescriptor(source,"r")){if(file==null)return;android.system.StructStat stat=android.system.Os.fstat(file.getFileDescriptor());if(inode!=0&&stat.st_ino==inode&&stat.st_size==0&&DocumentsContract.isDocumentUri(this,source))DocumentsContract.deleteDocument(getContentResolver(),source);}catch(Exception error){message("结果已保存，已清空的原包请从文件管理器检查后移除");}}
    private void salvage(){if(source==null){pick();return;}if(prefs.getString("output","").isEmpty()){pickOutput();return;}new AlertDialog.Builder(this).setTitle("从损坏 ZIP 找回文件").setMessage("只找回仍能解码且通过 CRC 校验的文件，保留原 ZIP。加密或已丢失的数据无法找回。扫描期间请等待，结束后会生成缺失条目报告。").setPositiveButton("扫描并找回文件",(d,w)->work(()->{runOnUiThread(()->pause.setVisibility(View.GONE));File results=new File(getFilesDir(),"results");results.mkdirs();File output=new File(results,"ZIP恢复-"+UUID.randomUUID());JSONObject report=(JSONObject)answer(HatchRecovery.salvage(staged().getAbsolutePath(),output.getAbsolutePath()));export(output);message("已找回 "+report.getLong("files")+" 个文件；"+(report.optBoolean("complete")?"目录完整":"部分内容无法找回，详见输出报告"));})).setNegativeButton("取消",null).show();}
    private String pendingState(JSONObject item){
        if(item.optBoolean("finished")&&item.optBoolean("started"))return "已解压，等待保存结果";
        return (item.optBoolean("finished")?"可重新解压":item.optBoolean("started")?"解压未完成":"等待开始解压")
                +(item.optBoolean("inPlace")?" · 回收原包空间":" · 保留原包");
    }
    private boolean canRestore(JSONObject item){return item.optBoolean("inPlace")&&item.optBoolean("started")&&!item.optBoolean("finished");}
    private void showPendingActions(JSONObject item){
        boolean finished=item.optBoolean("finished"),started=item.optBoolean("started"),reclaim=item.optBoolean("inPlace");
        String next=finished&&started?"继续保存结果":finished?"重新解压":started?"继续解压":"开始解压";
        String[] options=canRestore(item)?new String[]{next,"恢复剩余压缩包并结束任务"}:new String[]{next};
        new AlertDialog.Builder(this).setTitle(pendingState(item)).setItems(options,(dialog,choice)->{
            if(choice==0)startExtraction(reclaim,item);else restore(item);
        }).setNegativeButton("返回",null).show();
    }
    private void pending(){
        try{
            JSONArray records=(JSONArray)answer(Native.listRuns());
            if(records.length()==0){message("没有未完成的原生任务。普通导出失败结果可在主界面查看结果中补导出。");return;}
            String[] labels=new String[records.length()];for(int i=0;i<labels.length;i++){
                JSONObject item=records.getJSONObject(i);labels[i]=item.getString("displayName")+"\n"+pendingState(item);
            }
            new AlertDialog.Builder(this).setTitle("选择未完成任务").setItems(labels,(d,index)->{
                try{
                    JSONObject item=records.getJSONObject(index);clearStaged();entries.clear();
                    source=Uri.parse(item.getString("documentUri"));displayName=item.getString("displayName");updateSourceLabel();browseFolder("");
                    showPendingActions(item);
                }catch(Exception error){message(error.getMessage());}
            }).show();
        }catch(Throwable error){message(error.getMessage());}
    }
    private void restore(JSONObject item){new AlertDialog.Builder(this).setTitle("恢复剩余压缩包").setMessage("将尚未取出的内容恢复为标准归档，并结束此任务。已取出且未改动的文件可能被重新收回归档，请先确认。").setPositiveButton("恢复",(d,w)->{String pwd=password.getText().toString();work(()->{try(ParcelFileDescriptor fd=getContentResolver().openFileDescriptor(source,item.optBoolean("inPlace")?"rw":"r")){if(fd==null)throw new IOException("无法打开来源");boolean isPrimary=primary(fd);JSONObject opened=(JSONObject)answer(Native.open(fd.detachFd(),source.toString(),displayName,isPrimary));long id=opened.getLong("handle");try{Object report=answer(Native.restoreWith(item.getString("run"),pwd));message("恢复完成："+report);}finally{Native.release(id);}}});}).setNegativeButton("取消",null).show();}
    public void onBackPressed(){
        if(busy){message(pause.getVisibility()==View.VISIBLE?"请先暂停当前操作，等操作停止后返回。":"请等待当前操作完成后再返回。");return;}
        if(browsing){showBrowser(false);showStatus("");return;}super.onBackPressed();
    }
    private void clearStaged(){if(staged!=null){ArchiveEngine.remove(staged.getParentFile());staged=null;}}
    protected void onDestroy(){if(isFinishing()){stop.set(true);if(run!=null)try{Native.cancel(run);}catch(Throwable ignored){}worker.shutdown();if(!busy)clearStaged();}super.onDestroy();}
}
