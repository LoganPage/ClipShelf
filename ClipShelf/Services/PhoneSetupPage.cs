using System.Net;

namespace ClipShelf;

/// <summary>The page the phone opens from the QR code: the connection address and the setup steps.</summary>
internal static class PhoneSetupPage
{
    internal static string Html(string ip, int port, string host, string token, bool hasShortcut)
    {
        string byIp = $"http://{ip}:{port}/c/{token}", byName = $"http://{WebUtility.HtmlEncode(host)}:{port}/c/{token}";
        const string manual = """
              <ol type="a">
                <li>打开“快捷指令”，新建一个，命名为 <b>ClipShelf</b></li>
                <li>添加<b>获取剪贴板</b></li>
                <li>添加<b>计数</b>：计算“剪贴板”的“项目”</li>
                <li>添加<b>从输入中获取文本</b>：输入选“剪贴板”</li>
                <li>添加<b>获取 URL 内容</b>：粘贴连接地址；方法选 POST；请求体选 JSON；加两个“文本”字段：<br><code>text</code> 填上一步的“文本”，<code>count</code> 填“计数”</li>
                <li>添加<b>获取词典值</b>：取 <code>text</code> 的值</li>
                <li>添加<b>如果</b>“词典值”<b>有任何值</b>：里面放<b>拷贝至剪贴板</b>，内容选“词典值”</li>
              </ol>
              """;
        string install = hasShortcut
            ? $"<a class=\"button\" href=\"/c/{token}/ClipShelf.shortcut\">安装快捷指令</a><p>下载后点开文件，把刚才复制的地址粘贴进去。</p><details><summary>安装不了？手动添加（只能传文字）</summary>{manual}</details>"
            : manual;
        return $$"""
            <!DOCTYPE html><html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>ClipShelf 手机互传</title>
            <style>:root{color-scheme:light dark}body{font:17px/1.6 -apple-system,sans-serif;max-width:36rem;margin:0 auto;padding:24px 20px 48px}h1{font-size:26px;margin:0 0 4px}textarea{box-sizing:border-box;width:100%;font:14px/1.5 ui-monospace,monospace;padding:12px;border-radius:12px;border:1px solid #8886;resize:none}.button{display:block;box-sizing:border-box;text-align:center;text-decoration:none;font:600 17px -apple-system,sans-serif;width:100%;padding:13px;border:0;border-radius:12px;background:#0a68d8;color:#fff;margin:8px 0 4px}li{margin:10px 0}small{opacity:.7}h2{font-size:19px;margin:28px 0 8px}summary{color:#0a68d8;padding:8px 0}</style></head>
            <body><h1>ClipShelf 手机互传</h1><p><small>已连上电脑，只需设置一次。</small></p>
            <h2>1. 复制连接地址</h2><textarea id="address" rows="3" readonly aria-label="连接地址">{{byIp}}</textarea><button id="copy" class="button">复制连接地址</button><small id="kind"></small>
            <h2>2. 安装快捷指令</h2>{{install}}
            <h2>3. 运行一次</h2><p>在“快捷指令”里点一下 <b>ClipShelf</b>，有提示就选“始终允许”。电脑上出现手机的文字就成功了。</p>
            <h2>4. 绑定按钮</h2><p>有操作按钮：设置 → 操作按钮 → 快捷指令 → ClipShelf。<br>没有：设置 → 辅助功能 → 触控 → 轻点背面 → 轻点两下 → ClipShelf。</p><p>以后复制完按一下就传；电脑上有新文字或图片时，按一下就到手机。</p>
            <h2>传图片</h2><p>刚截的图（3 分钟内）和复制的图片，按一下按钮就传。相册里的照片可以多选，点“分享”，往下滑到列表里选 <b>ClipShelf</b>。</p><p>电脑上截图或复制图片文件后，在手机上按一下：单张进剪贴板，多张存进相册。</p>
            <details><summary>截图后自动传（iOS 27 起，可选）</summary><p>快捷指令 → 自动化 → ＋，搜索“截图”（Screenshot），选“保存截图时”。</p><p>再搜索并加入“运行快捷指令”（Run Shortcut），选 <b>ClipShelf</b>，“输入”留空。展开第一块，关掉“通知”。</p><p>以后截图保存后就会自动传，左下角的缩略图消失才算保存。</p></details>
            <details><summary>想不按也能传（可选）</summary><p>快捷指令 → 自动化 → 新建 → App，选常用 app，勾选“已打开”和“已关闭”，选“立即运行”，动作选 <b>ClipShelf</b>。打开或离开这些 app 时会自动传。不要选密码管理器和银行类 app。</p></details>
            <p><small>连接地址相当于密码，不要发给别人。</small></p>
            <script>
            const box=document.getElementById('address'),kind=document.getElementById('kind'),button=document.getElementById('copy');
            kind.textContent='使用电脑的 IP。电脑 IP 变化后需要重新设置。';
            fetch('http://{{WebUtility.HtmlEncode(host)}}:{{port}}/ping').then(r=>{if(r.ok){box.value='{{byName}}';kind.textContent='使用电脑名称，IP 变化也不影响。'} }).catch(()=>{});
            button.onclick=()=>{box.focus();box.setSelectionRange(0,box.value.length);button.textContent=document.execCommand('copy')?'已复制':'请长按上方地址复制'};
            </script></body></html>
            """;
    }
}
