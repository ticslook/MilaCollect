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

// Números que contam de 0 até o valor ao entrar na tela (uma vez só). O HTML já traz o valor final
// (busca, leitores de tela e quem está sem JS); aqui só anima. Formato brasileiro e prefixo/sufixo mantidos.
(function () {
    var alvos = document.querySelectorAll('[data-contar]');
    if (!alvos.length || !('IntersectionObserver' in window)) return;
    if (window.matchMedia('(prefers-reduced-motion: reduce)').matches) return;
    var duracao = 1500;
    var fmt = function (v, casas) {
        return v.toLocaleString('pt-BR', { minimumFractionDigits: casas, maximumFractionDigits: casas });
    };
    var itens = [];
    alvos.forEach(function (el) {
        var texto = el.textContent.trim();
        var m = texto.match(/^([^\d]*)([\d.]+(?:,\d+)?)(.*)$/);
        if (!m) return;
        var numero = m[2];
        var casas = numero.indexOf(',') >= 0 ? numero.split(',')[1].length : 0;
        var valor = parseFloat(numero.replace(/\./g, '').replace(',', '.'));
        if (!isFinite(valor)) return;
        // Largura do valor final reservada: o layout não pula enquanto os dígitos mudam.
        el.style.display = 'inline-block';
        el.style.minWidth = el.getBoundingClientRect().width + 'px';
        el.setAttribute('aria-label', texto);
        itens.push({ el: el, antes: m[1], depois: m[3], valor: valor, casas: casas, texto: texto });
        el.textContent = m[1] + fmt(0, casas) + m[3];
    });
    var animar = function (it) {
        var inicio = null;
        var passo = function (t) {
            if (inicio === null) inicio = t;
            var p = Math.min(1, (t - inicio) / duracao);
            var e = 1 - Math.pow(1 - p, 3); // desacelera no fim
            it.el.textContent = p < 1 ? it.antes + fmt(it.valor * e, it.casas) + it.depois : it.texto;
            if (p < 1) requestAnimationFrame(passo);
        };
        requestAnimationFrame(passo);
    };
    var obs = new IntersectionObserver(function (entradas) {
        entradas.forEach(function (e) {
            if (!e.isIntersecting) return;
            obs.unobserve(e.target);
            itens.forEach(function (it) { if (it.el === e.target) animar(it); });
        });
    }, { threshold: 0.6 });
    itens.forEach(function (it) { obs.observe(it.el); });
})();
