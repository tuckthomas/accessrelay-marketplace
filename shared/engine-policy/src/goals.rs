//! Prioritized goals, vetoes and hysteresis. The plugin owns the vocabulary.
#[derive(Clone, Copy)]
pub struct Goal {
    pub kind: usize,
    pub amount: Option<u32>,
    pub across_games: bool,
}
#[derive(Clone, Copy)]
pub struct OptionScore<const N: usize> {
    pub id: u32,
    pub value: f64,
    pub helps: [f64; N],
    pub breaks: [bool; N],
}
pub struct Goals<const N: usize> {
    order: Vec<Goal>,
    done: [u32; N],
    last: Option<u32>,
}
impl<const N: usize> Goals<N> {
    pub fn new(order: Vec<Goal>) -> Option<Self> {
        if order.iter().enumerate().any(|(i, g)| {
            g.kind >= N || g.amount == Some(0) || order[..i].iter().any(|x| x.kind == g.kind)
        }) {
            return None;
        }
        Some(Self {
            order,
            done: [0; N],
            last: None,
        })
    }
    pub fn count(&mut self, kind: usize, amount: u32) {
        if self.order.iter().any(|g| g.kind == kind) {
            self.done[kind] = self.done[kind].saturating_add(amount);
        }
    }
    pub fn progress(&self, kind: usize) -> u32 {
        self.done.get(kind).copied().unwrap_or(0)
    }
    pub fn new_game(&mut self) {
        for g in &self.order {
            if !g.across_games {
                self.done[g.kind] = 0;
            }
        }
        self.last = None;
    }
    fn open(&self, g: &Goal) -> bool {
        g.amount.is_none_or(|n| self.done[g.kind] < n)
    }
    pub fn finished(&self) -> bool {
        !self.order.is_empty() && !self.order.iter().any(|g| self.open(g))
    }
    pub fn choose(&mut self, options: &[OptionScore<N>]) -> Option<(u32, Option<usize>)> {
        for g in self
            .order
            .iter()
            .filter(|g| self.open(g))
            .map(|g| Some(g.kind))
            .chain([None])
        {
            let mut current = None;
            let mut best = None::<(u32, f64, f64)>;
            for o in options {
                if !o.value.is_finite()
                    || self.order.iter().any(|x| self.open(x) && o.breaks[x.kind])
                {
                    continue;
                }
                let score = g.map_or(o.value, |i| o.helps[i]);
                if !score.is_finite() || g.is_some() && score <= 0. {
                    continue;
                }
                if Some(o.id) == self.last {
                    current = Some((o.id, score));
                }
                if best.is_none_or(|(_, s, v)| score > s || score == s && o.value > v) {
                    best = Some((o.id, score, o.value));
                }
            }
            if let Some((id, s, _)) = best {
                let chosen = current.filter(|(_, v)| s - *v < 0.1).map_or(id, |c| c.0);
                self.last = Some(chosen);
                return Some((chosen, g));
            }
        }
        self.last = None;
        None
    }
}
#[cfg(test)]
mod cases {
    use super::*;
    #[test]
    fn priority_veto_margin_and_restart() {
        let mut goals = Goals::new(vec![
            Goal {
                kind: 0,
                amount: Some(1),
                across_games: true,
            },
            Goal {
                kind: 1,
                amount: Some(2),
                across_games: false,
            },
        ])
        .unwrap();
        let a = OptionScore {
            id: 1,
            value: 1.,
            helps: [0.8, 0.],
            breaks: [false; 2],
        };
        let mut b = OptionScore {
            id: 2,
            value: 2.,
            helps: [0.87, 1.],
            breaks: [true, false],
        };
        assert_eq!(goals.choose(&[a, b]), Some((1, Some(0))));
        b.breaks = [false; 2];
        assert_eq!(goals.choose(&[a, b]), Some((1, Some(0))));
        goals.count(0, 1);
        assert_eq!(goals.choose(&[a, b]), Some((2, Some(1))));
        goals.count(1, 2);
        assert!(goals.finished());
        goals.new_game();
        assert_eq!(goals.progress(0), 1);
        assert_eq!(goals.progress(1), 0);
    }
}
