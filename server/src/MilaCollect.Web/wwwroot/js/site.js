// MilaCollect: só o essencial (cabeçalho ao rolar e revelação das seções). Sem dependências.
(function () {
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
