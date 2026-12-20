(function () {
    if ('serviceWorker' in navigator) {
        window.addEventListener('load', function () {
            navigator.serviceWorker.register('/sw.js').catch(function () { });
        });
    }

    let deferredPrompt = null;

    function isStandalone() {
        return window.matchMedia('(display-mode: standalone)').matches || window.navigator.standalone === true;
    }

    function createInstallBanner() {
        if (isStandalone() || document.getElementById('pwaInstallBtn') || sessionStorage.getItem('pwaInstallDismissed') === '1') {
            return;
        }

        const wrap = document.createElement('div');
        wrap.id = 'pwaInstallBtn';
        wrap.style.cssText = 'position:fixed;bottom:18px;left:18px;z-index:9999;display:flex;align-items:center;gap:8px;background:#01443c;color:#fff;padding:10px 14px;border-radius:14px;box-shadow:0 10px 25px rgba(0,0,0,0.22);font-family:Inter,sans-serif;font-size:12px;font-weight:700;border:1px solid rgba(255,255,255,0.18);';

        const btn = document.createElement('button');
        btn.type = 'button';
        btn.innerHTML = '<i class="fas fa-download" style="margin-right:6px;"></i>Install App';
        btn.style.cssText = 'background:transparent;border:none;color:#fff;cursor:pointer;font-weight:700;font-size:12px;padding:0;';
        btn.onclick = async function () {
            if (!deferredPrompt) return;
            deferredPrompt.prompt();
            const choice = await deferredPrompt.userChoice;
            deferredPrompt = null;
            if (choice && choice.outcome === 'accepted') {
                wrap.remove();
            }
        };

        const closeBtn = document.createElement('button');
        closeBtn.type = 'button';
        closeBtn.innerHTML = '&times;';
        closeBtn.title = 'Dismiss';
        closeBtn.style.cssText = 'background:rgba(255,255,255,0.15);border:none;color:#fff;cursor:pointer;width:20px;height:20px;border-radius:50%;font-size:14px;line-height:18px;text-align:center;margin-left:4px;';
        closeBtn.onclick = function () {
            sessionStorage.setItem('pwaInstallDismissed', '1');
            wrap.remove();
        };

        wrap.appendChild(btn);
        wrap.appendChild(closeBtn);
        document.body.appendChild(wrap);
    }

    window.addEventListener('beforeinstallprompt', function (e) {
        e.preventDefault();
        deferredPrompt = e;
        createInstallBanner();
    });

    window.addEventListener('appinstalled', function () {
        deferredPrompt = null;
        const el = document.getElementById('pwaInstallBtn');
        if (el) el.remove();
    });
})();
