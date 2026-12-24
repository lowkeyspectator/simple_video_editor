package local.simplevideoeditor

import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.sin
import kotlin.random.Random
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class TimeLeftTest {
    /** An export that is looked at once a second. */
    private class Run(val left: TimeLeft = TimeLeft()) {
        var now = 1000.0
        var progress = 0.0
        /** When the words changed, and whether to a longer wait. */
        val changes = mutableListOf<Pair<Double, Boolean>>()
        private var said: Wait = Wait.Unknown
        private var saidFor = 0.0

        init { left.add(progress, now) }

        fun step(speed: Double, after: Double = 1.0): Double? {
            now += after
            progress = min(progress + speed * after, 1.0)
            left.add(progress, now)
            val wait = waiting(left.seconds)
            if (wait != said) {
                val value = left.seconds
                if (said != Wait.Unknown && value != null) changes += now to (value > saidFor)
                said = wait
            }
            left.seconds?.let { saidFor = it }
            return left.seconds
        }

        fun calm() {
            for ((a, b) in changes.zipWithNext()) assertTrue("up and down again at $a, $b", a.second == b.second || b.first - a.first >= 5)
        }
    }

    private fun near(truth: Double, said: Double?, at: Any) = assertTrue("$at: $said, not $truth", said != null && abs(said - truth) <= max(truth * 0.15, 2.0))

    @Test fun nothingIsSaidTooEarly() {
        val run = Run()
        assertNull(run.left.seconds)
        assertNull("only a second", run.step(0.05))
        assertTrue(run.step(0.05) != null)
        val slow = Run()
        repeat(9) { assertNull("less than 1 %", slow.step(0.001)) }
        near(990.0, slow.step(0.001), "at 1 %")
        val late = Run()
        repeat(60) { assertNull(late.step(0.0)) }
        late.step(0.01)
        near(98.0, late.step(0.01), "getting ready doesn't count")
    }

    @Test fun aSteadyExport() {
        for (length in listOf(30, 90, 300, 1200)) {
            val run = Run()
            for (t in 1..length) {
                val said = run.step(1.0 / length)
                if (t >= 20) near((length - t).toDouble(), said, "$length s, $t")
            }
            assertTrue("$length s: ${run.changes}", run.changes.none { it.second })
            assertEquals(Wait.Almost, waiting(run.left.seconds))
        }
    }

    @Test fun aWobblySpeedDoesNotFlicker() {
        for (seed in 1..50) for (period in listOf(0, 7, 20, 60)) {
            val random = Random(seed)
            val run = Run()
            var t = 0
            while (run.progress < 1) {
                val wobble = if (period == 0) random.nextDouble(-0.2, 0.2) else 0.2 * sin(2 * PI * (t + seed) / period)
                val said = run.step((1 + wobble) / 300)
                val truth = (1 - run.progress) * 300
                // The last 20 seconds can be a fifth slower than the whole, so the guess can be a quarter off by itself.
                if (++t >= 20) assertTrue("seed $seed, $period, $t: $said, not $truth", said != null && abs(said - truth) <= max(truth * 0.3, 10.0))
            }
            run.calm()
            assertTrue("seed $seed, $period: ${run.changes.size} changes", run.changes.size <= 16)
        }
    }

    @Test fun clipsThatAreSlowerAndFaster() {
        val run = Run()
        var t = 0
        while (run.progress < 1) {
            val said = run.step(if (t++ / 40 % 2 == 0) 0.002 else 0.005)
            // Never far outside what the slow and the fast clips would each give.
            if (t >= 20) assertTrue("$t: $said at ${run.progress}", said != null && said >= (1 - run.progress) / 0.005 * 0.7 - 5 && said <= (1 - run.progress) / 0.002 * 1.2 + 5)
        }
        run.calm()
    }

    @Test fun standingStill() {
        val run = Run()
        repeat(100) { run.step(0.002) }
        var before = run.left.seconds!!
        val first = before
        repeat(15) {
            val said = run.step(0.0)!!
            assertTrue("shrank from $before to $said", said >= before)
            assertTrue("jumped from $before to $said", said - before <= 0.5)
            before = said
        }
        assertTrue("$first, then $before", before > first)
        for (t in 1..100) {
            val said = run.step(0.002)
            if (t >= 20) near((1 - run.progress) / 0.002, said, "$t after")
        }
        run.calm()
    }

    @Test fun aLongStandstillKeepsGrowingSlowly() {
        val run = Run()
        repeat(100) { run.step(0.002) }
        val first = run.left.seconds!!
        repeat(600) { run.step(0.0) }
        assertTrue(run.left.seconds!! in first + 250..first + 300)
    }

    @Test fun afterSleepItBeginsAnew() {
        val run = Run()
        repeat(60) { run.step(0.005) }
        assertNull(run.step(0.0001, after = 600.0))
        assertNull(run.step(0.01))
        near((1 - run.progress - 0.01) / 0.01, run.step(0.01), "the new speed")
    }

    @Test fun whenItBeginsAgain() {
        val run = Run()
        repeat(60) { run.step(0.005) }
        run.progress = 0.0
        assertNull(run.step(0.0))
        run.step(0.02)
        near(48.0, run.step(0.02), "the new speed")
    }

    @Test fun threeHours() {
        val run = Run()
        for (t in 1..10_000) {
            // As little as the app can tell apart.
            val said = run.step((t * 0.0001).toFloat().toDouble() - run.progress)
            if (t < 100) assertNull("$t", said) else if (t >= 102) near(10_000.0 - t, said, t)
        }
        run.calm()
        assertTrue(run.changes.none { it.second })
    }

    @Test fun twoSecondsInAll() {
        val run = Run()
        assertNull(run.step(0.5))
        assertEquals(Wait.Almost, waiting(run.step(0.5)))
    }

    @Test fun theWords() {
        fun check(wait: Wait, vararg seconds: Double) = seconds.forEach { assertEquals("$it", wait, waiting(it)) }
        assertEquals(Wait.Unknown, waiting(null))
        check(Wait.Almost, 0.0, 4.999)
        check(Wait.Seconds(10), 5.0, 10.0)
        check(Wait.Seconds(20), 10.001, 20.0)
        check(Wait.Seconds(30), 20.001, 30.0)
        check(Wait.Seconds(40), 30.001, 40.0)
        check(Wait.Seconds(50), 40.001, 50.0)
        check(Wait.Minutes(1), 50.001, 60.0, 89.999)
        check(Wait.Minutes(2), 90.0, 149.999)
        check(Wait.Minutes(59), 3569.999)
        check(Wait.Hours(1, 0), 3570.0, 3600.0, 3629.999)
        check(Wait.Hours(1, 1), 3630.0)
        check(Wait.Hours(1, 5), 3900.0)
        check(Wait.Hours(2, 0), 7200.0)
        check(Wait.Hours(24, 0), 86_400.0)
        check(Wait.Unknown, 86_400.001, Double.POSITIVE_INFINITY)
    }
}
