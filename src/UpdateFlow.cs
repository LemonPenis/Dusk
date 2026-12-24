using System;
using System.IO;
using System.Threading;

namespace Dusk
{
    internal sealed partial class Runtime
    {
        CancellationTokenSource request;
        internal Upgrade Pending {get;private set;}

        void CancelUpdate(){
            if(request==null)return;
            request.Cancel();
        }
        async void Update(){
            if(request!=null||disposed||quitting||picking)return;
            var source=request=new CancellationTokenSource();
            string temp=null;
            bool downloaded=false;
            string result="更新未完成，请重试。";
            try{
                view.UpdateStatus("正在检查 GitHub 正式版…",null,true,true);
                var release=await ReleaseClient.CheckAsync(source.Token);
                source.Token.ThrowIfCancellationRequested();
                if(!Upgrade.Newer(release.Version)){
                    result="当前已是最新版本。";return;
                }
                string message="正在下载 "+release.Tag+"…";
                view.UpdateStatus(message,0,true,true);
                var progress=new Progress<int>(percent=>{
                    if(!disposed && request==source && !source.IsCancellationRequested)
                        view.UpdateStatus(message,percent,true,true);
                });
                temp=Path.Combine(Path.GetDirectoryName(Upgrade.Executable),".Dusk-"+Guid.NewGuid().ToString("N")+".tmp");
                await ReleaseClient.DownloadAsync(release,temp,progress,source.Token);
                downloaded=true;
                source.Token.ThrowIfCancellationRequested();
                if(disposed||quitting||paused||locked||view.Picking){
                    result="更新已暂停，请回到设置页重试。";return;
                }
                view.UpdateStatus("校验通过，正在重启…",100,true,false);
                Flush();
                if(dirty){result="设置保存失败，已停止更新。";return;}
                Pending=new Upgrade(Upgrade.Executable,temp,release);
                downloaded=false;
                Quit();
            } catch(OperationCanceledException){
                result="已取消更新，当前版本未改变。";
            } catch(InvalidDataException ex){
                result=ex.Message;
            } catch(TimeoutException){
                result="连接超时，请稍后重试。";
            } catch(UnauthorizedAccessException){
                result="无法写入。请把程序移到可写目录后重试。";
            } catch(BadImageFormatException){
                result="下载的文件不是有效的暮屏程序。";
            } catch(IOException){
                result="文件写入失败，请检查空间和占用情况。";
            } catch(Exception){
                result="未能完成更新，请检查网络后重试。";
            } finally {
                if(downloaded)try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}
                request=null;
                source.Dispose();
                if(!disposed&&!quitting)view.UpdateStatus(result,null,false,false);
            }
        }
    }
}
