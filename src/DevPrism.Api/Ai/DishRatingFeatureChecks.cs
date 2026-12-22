// Spec: 10_AGENT_ORCHESTRATION. Offline shell checks for the supported DishRating delivery profile.
namespace DevPrism.Api.Ai;

internal sealed partial class DotNetReactBootstrap
{
    // This runner, not the model, controls every command and the acceptance checks.
    private const string NewDishApiChecks = ApiChecks + "\n" + """
        before=$(cat /work/dishes)
        url=http://127.0.0.1:5080/api/dishes
        for body in '{}' '{"name":"   "}'; do
          wget -S -O /work/error --header='Content-Type: application/json' --post-data="$body" "$url" >/work/status 2>&1 && exit 1
          grep -q '400 Bad Request' /work/status
        done
        wget -qO /work/unchanged "$url"
        test "$(cat /work/unchanged)" = "$before"
        wget -S -O /work/created --header='Content-Type: application/json' --post-data='{"name":"  Prism test dish  "}' "$url" >/work/status 2>&1
        grep -q '201 Created' /work/status
        grep -Eq '"id":[0-9]+' /work/created
        grep -q '"name":"Prism test dish"' /work/created
        wget -qO /work/after "$url"
        grep -Fq "$(cat /work/created)" /work/after
        kill "$pid"
        wait "$pid" || true
        ASPNETCORE_URLS=http://127.0.0.1:5080 dotnet api/bin/Release/net10.0/DishRating.Api.dll >/work/api.log 2>&1 &
        pid=$!
        for i in 1 2 3 4 5 6 7 8 9 10; do
          if wget -qO /work/restarted "$url" 2>/dev/null; then break; fi
          sleep 1
        done
        test "$(cat /work/restarted)" = "$before"
        printf '\nPrism: missing/blank names, trimming, 201, list refresh and restart checks passed.\n'
        """;

    private const string NewDishWebChecks = """
        cd /work/web
        ln -s /starter/node_modules node_modules
        export HOME=/work UV_THREADPOOL_SIZE=2 RAYON_NUM_THREADS=2
        npm run build -- --configLoader native
        npm test
        node --input-type=module <<'NODE'
        import { strict as assert } from 'node:assert'
        import { createDish } from './src/dishes.js'
        const added = { id: 3, name: 'Prism test dish' }
        assert.deepEqual(await createDish(added.name, async (url, options) => {
          assert.equal(url, '/api/dishes')
          assert.equal(options.method, 'POST')
          assert.deepEqual(JSON.parse(options.body), { name: added.name })
          return { ok: true, json: async () => added }
        }), added)
        await assert.rejects(() => createDish('bad', async () => ({ ok: false, json: async () => ({ error: 'Bad name' }) })))
        console.log('Prism: React build, existing frontend tests and both createDish checks passed.')
        NODE
        """;

    private const string DeleteDishApiChecks = ApiChecks + "\n" + """
        url=http://127.0.0.1:5080/api/dishes
        test "$(curl -sS -o /work/after -w '%{http_code}' -X DELETE "$url/1")" = 204
        wget -qO /work/remaining "$url"
        grep -q 'Mushroom risotto' /work/remaining
        if grep -q 'Tomato soup' /work/remaining; then exit 1; fi
        test "$(curl -sS -o /work/error -w '%{http_code}' -X DELETE "$url/99999")" = 404
        printf '\nPrism: Delete Dish tests passed (remove, preserve other dishes, missing ID).\n'
        """;
}
