// MilaCollect: só o essencial (cabeçalho ao rolar e revelação das seções). Sem dependências.
(function () {
    // Página aberta pelo app (WebView): "Gerar PDF" chama a impressão do Android (o app intercepta este endereço).
    if (document.querySelector('[data-modo-app]'))
        window.MilaApp = { imprimir: function () { location.href = 'milacollect-imprimir://painel'; } };
    var topo = document.querySelector('[data-topo]');
    if (topo && document.querySelector('.hero')) {
        var marcar = function () { topo.classList.toggle('rolado', window.scrollY > 40); };
        marcar();
        window.addEventListener('scroll', marcar, { passive: true });
    }

    var itens = document.querySelectorAll('.revelar');
    var reduzir = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    if (!('IntersectionObserver' in window) || reduzir) {
        itens.forEach(function (el) { el.classList.add('visivel'); });
        return;
    }
    var obs = new IntersectionObserver(function (entradas) {
        entradas.forEach(function (e) {
            if (e.isIntersecting) {
                e.target.classList.add('visivel');
                obs.unobserve(e.target);
            }
        });
    }, { rootMargin: '0px 0px -8% 0px', threshold: 0.12 });
    itens.forEach(function (el) { obs.observe(el); });
})();

// Painel: copiar link/código e confirmar ações destrutivas.
document.addEventListener('click', function (e) {
    var b = e.target.closest('[data-copiar]');
    if (b) {
        var alvo = document.querySelector(b.getAttribute('data-copiar'));
        if (!alvo) return;
        var texto = alvo.textContent.trim();
        var feito = function () { var t = b.textContent; b.textContent = 'Copiado!'; setTimeout(function () { b.textContent = t; }, 1600); };
        if (navigator.clipboard) navigator.clipboard.writeText(texto).then(feito, function () { prompt('Copie:', texto); });
        else prompt('Copie:', texto);
        return;
    }
    var c = e.target.closest('[data-confirmar]');
    if (c && !confirm(c.getAttribute('data-confirmar'))) e.preventDefault();
});

// Menu dos cartões (⋮): um aberto por vez; fecha ao clicar fora ou com Esc (o foco volta ao botão).
document.addEventListener('click', function (e) {
    document.querySelectorAll('details.menu-cartao[open]').forEach(function (d) {
        if (!d.contains(e.target)) d.removeAttribute('open');
    });
});
document.addEventListener('keydown', function (e) {
    if (e.key !== 'Escape') return;
    var d = document.querySelector('details.menu-cartao[open]');
    if (d) { d.removeAttribute('open'); d.querySelector('summary').focus(); }
});
